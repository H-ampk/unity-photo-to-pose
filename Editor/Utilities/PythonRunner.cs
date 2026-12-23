using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace PhotoToPose.Editor
{
    internal enum PythonRunStatus
    {
        Completed,
        TimedOut,
        Cancelled,
        StartFailed
    }

    internal sealed class PythonRunResult
    {
        internal PythonRunStatus Status { get; }
        internal int ExitCode { get; }
        internal string Stdout { get; }
        internal int ProcessId { get; }
        internal bool StdoutExceeded { get; }

        internal PythonRunResult(
            PythonRunStatus status,
            int exitCode,
            string stdout,
            int processId,
            bool stdoutExceeded = false)
        {
            Status = status;
            ExitCode = exitCode;
            Stdout = stdout ?? "";
            ProcessId = processId;
            StdoutExceeded = stdoutExceeded;
        }
    }

    [InitializeOnLoad]
    internal static class PythonRunner
    {
        // Schema v2 worst-case payload is about 12 KiB. 1 MiB leaves a wide margin
        // while still bounding retained stdout. stderr is diagnostic only.
        internal const int StdoutByteLimit = 1024 * 1024;
        internal const int StderrByteLimit = 64 * 1024;
        private const int ReadBufferBytes = 4096;
        private const int StreamDrainMilliseconds = 5000;
        private const int StartHandoffMilliseconds = 5000;

        private static readonly object Gate = new object();
        private static readonly List<Process> Active = new List<Process>();
        private static readonly List<StartLease> Starting = new List<StartLease>();
        private static readonly Queue<Action> MainThreadWork = new Queue<Action>();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly int MainThreadId;
        private static int lastProcessId;
        private static int lifecycleEpoch;
        private static bool shuttingDown;

        internal static Action TestHoldAfterStart;

        static PythonRunner()
        {
            MainThreadId = Thread.CurrentThread.ManagedThreadId;
            EditorApplication.update += DrainMainThread;
            AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
            EditorApplication.quitting += Shutdown;
        }

        internal static bool IsMainThread =>
            Thread.CurrentThread.ManagedThreadId == MainThreadId;

        internal static int ActiveCount
        {
            get { lock (Gate) return Active.Count; }
        }

        internal static int[] ManagedProcessIds
        {
            get
            {
                lock (Gate)
                {
                    var ids = new List<int>(Active.Count + Starting.Count);
                    CollectProcessIds(Active, ids);
                    for (int i = 0; i < Starting.Count; i++)
                    {
                        Process process = Starting[i].Process;
                        if (process == null) continue;
                        try { ids.Add(process.Id); }
                        catch (Exception) { }
                    }

                    return ids.ToArray();
                }
            }
        }

        internal static int LastProcessId
        {
            get { lock (Gate) return lastProcessId; }
        }

        internal static bool IsShuttingDown
        {
            get { lock (Gate) return shuttingDown; }
        }

        internal static void Post(Action action)
        {
            if (action == null) return;
            if (IsMainThread)
            {
                action();
                return;
            }

            lock (Gate) MainThreadWork.Enqueue(action);
        }

        internal static Task<PythonRunResult> RunAsync(
            string executable,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            return Task.Run(() => Run(executable, arguments, timeout, cancellationToken),
                CancellationToken.None);
        }

        internal static void KillAll()
        {
            StopTracked(false);
        }

        internal static void Shutdown()
        {
            StopTracked(true);
        }

        internal static void ResetLifecycle()
        {
            lock (Gate)
            {
                shuttingDown = false;
                TestHoldAfterStart = null;
            }
        }

        private static void StopTracked(bool shutdown)
        {
            StartLease[] pending;
            Process[] tracked;
            lock (Gate)
            {
                if (shutdown)
                    shuttingDown = true;
                lifecycleEpoch++;
                pending = Starting.ToArray();
                tracked = Active.ToArray();
            }

            WaitForStartHandoff(pending);

            Process[] snapshot;
            lock (Gate) snapshot = SnapshotManagedProcesses(tracked, pending);

            foreach (var process in snapshot)
                Stop(process);

            lock (Gate) snapshot = SnapshotManagedProcesses(tracked, pending);
            foreach (var process in snapshot)
                Stop(process);
        }

        private static void WaitForStartHandoff(StartLease[] pending)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(StartHandoffMilliseconds);
            lock (Gate)
            {
                while (HasIncompleteStart(pending))
                {
                    int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining <= 0)
                        return;
                    Monitor.Wait(Gate, remaining);
                }
            }
        }

        private static bool HasIncompleteStart(StartLease[] pending)
        {
            for (int i = 0; i < pending.Length; i++)
            {
                if (!pending[i].StartCompleted)
                    return true;
            }

            return false;
        }

        private static Process[] SnapshotManagedProcesses(Process[] tracked, StartLease[] pending)
        {
            var processes = new List<Process>(tracked.Length + pending.Length);
            for (int i = 0; i < tracked.Length; i++)
                AddProcess(processes, tracked[i]);

            for (int i = 0; i < pending.Length; i++)
                AddProcess(processes, pending[i].Process);

            return processes.ToArray();
        }

        private static void AddProcess(List<Process> processes, Process process)
        {
            if (process != null && !processes.Contains(process))
                processes.Add(process);
        }

        private static void CollectProcessIds(List<Process> processes, List<int> ids)
        {
            for (int i = 0; i < processes.Count; i++)
            {
                Process process = processes[i];
                if (process == null) continue;
                try { ids.Add(process.Id); }
                catch (Exception) { }
            }
        }

        private static void DrainMainThread()
        {
            while (true)
            {
                Action action;
                lock (Gate)
                {
                    if (MainThreadWork.Count == 0) return;
                    action = MainThreadWork.Dequeue();
                }

                try { action(); }
                catch (Exception) { }
            }
        }

        private static PythonRunResult Run(
            string executable,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(executable) || arguments == null)
                return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
            if (Path.IsPathRooted(executable) && !File.Exists(executable))
                return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
            if (cancellationToken.IsCancellationRequested)
                return new PythonRunResult(PythonRunStatus.Cancelled, -1, "", 0);

            int epoch;
            lock (Gate)
            {
                if (shuttingDown)
                    return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
                epoch = lifecycleEpoch;
            }

            var start = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument ?? "");
            start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            start.EnvironmentVariables["PYTHONUTF8"] = "1";

            Process process = null;
            StartLease lease = null;
            int processId = 0;
            Task<BoundedRead> stdoutTask = null;
            Task<BoundedRead> stderrTask = null;
            try
            {
                process = new Process { StartInfo = start, EnableRaisingEvents = true };
                lock (Gate)
                {
                    if (shuttingDown)
                        return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
                    epoch = lifecycleEpoch;
                    lease = new StartLease { Process = process };
                    Starting.Add(lease);
                }

                bool started;
                try
                {
                    started = process.Start();
                }
                catch (Exception)
                {
                    CompleteStart(lease, null);
                    throw;
                }

                if (!started)
                {
                    CompleteStart(lease, null);
                    return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);
                }

                processId = process.Id;
                lock (Gate)
                {
                    lastProcessId = processId;
                    lease.StartCompleted = true;
                    Monitor.PulseAll(Gate);
                }

                HoldAfterStart();

                bool reject;
                lock (Gate)
                {
                    reject = shuttingDown || lifecycleEpoch != epoch;
                    Starting.Remove(lease);
                    lease = null;
                    if (!reject)
                        Active.Add(process);
                    Monitor.PulseAll(Gate);
                }

                if (reject)
                {
                    Stop(process);
                    return new PythonRunResult(
                        cancellationToken.IsCancellationRequested
                            ? PythonRunStatus.Cancelled
                            : PythonRunStatus.StartFailed,
                        -1, "", processId);
                }

                stdoutTask = ReadBoundedAsync(process.StandardOutput.BaseStream, StdoutByteLimit);
                stderrTask = ReadBoundedAsync(process.StandardError.BaseStream, StderrByteLimit);
                var deadline = DateTime.UtcNow + timeout;
                var status = PythonRunStatus.Completed;

                while (!process.HasExited)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        status = PythonRunStatus.Cancelled;
                        Stop(process);
                        break;
                    }

                    if (DateTime.UtcNow >= deadline)
                    {
                        status = PythonRunStatus.TimedOut;
                        Stop(process);
                        break;
                    }

                    process.WaitForExit(50);
                }

                if (!process.HasExited)
                    Stop(process);

                BoundedRead stdout = ReadCompleted(stdoutTask);
                ReadCompleted(stderrTask);
                int exitCode = process.HasExited ? process.ExitCode : -1;
                if (status == PythonRunStatus.Completed && cancellationToken.IsCancellationRequested)
                    status = PythonRunStatus.Cancelled;
                if (stdout.Exceeded)
                    return new PythonRunResult(status, exitCode, "", processId, true);
                return new PythonRunResult(status, exitCode, stdout.Text, processId);
            }
            catch (Exception)
            {
                Stop(process);
                DrainQuietly(stdoutTask);
                DrainQuietly(stderrTask);
                return new PythonRunResult(
                    cancellationToken.IsCancellationRequested
                        ? PythonRunStatus.Cancelled
                        : PythonRunStatus.StartFailed,
                    -1, "", processId);
            }
            finally
            {
                ReleaseLease(lease, process);
                Stop(process);
                Untrack(process);
                process?.Dispose();
            }
        }

        private static void CompleteStart(StartLease lease, Process process)
        {
            if (lease == null) return;
            lock (Gate)
            {
                lease.Process = process;
                lease.StartCompleted = true;
                Monitor.PulseAll(Gate);
            }
        }

        private static void ReleaseLease(StartLease lease, Process process)
        {
            if (lease == null) return;
            lock (Gate)
            {
                if (lease.Process == null)
                    lease.Process = process;
                lease.StartCompleted = true;
                Starting.Remove(lease);
                Monitor.PulseAll(Gate);
            }
        }

        private static void HoldAfterStart()
        {
            Action hold;
            lock (Gate) hold = TestHoldAfterStart;
            hold?.Invoke();
        }

        private static async Task<BoundedRead> ReadBoundedAsync(Stream stream, int limit)
        {
            var kept = new MemoryStream(Math.Min(limit, ReadBufferBytes));
            var buffer = new byte[ReadBufferBytes];
            bool exceeded = false;
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0)
                        break;
                    if (exceeded)
                        continue;

                    int remaining = limit - (int)kept.Length;
                    if (read <= remaining)
                    {
                        kept.Write(buffer, 0, read);
                    }
                    else
                    {
                        if (remaining > 0)
                            kept.Write(buffer, 0, remaining);
                        exceeded = true;
                    }
                }

                if (exceeded)
                    return new BoundedRead("", true);

                try
                {
                    return new BoundedRead(StripBom(Utf8.GetString(kept.ToArray())), false);
                }
                catch (DecoderFallbackException)
                {
                    return new BoundedRead("", false);
                }
            }
            catch (Exception)
            {
                return new BoundedRead("", exceeded);
            }
            finally
            {
                kept.Dispose();
            }
        }

        private static BoundedRead ReadCompleted(Task<BoundedRead> read)
        {
            try
            {
                if (read == null || !read.Wait(StreamDrainMilliseconds))
                    return new BoundedRead("", false);
                return read.Result;
            }
            catch (Exception)
            {
                return new BoundedRead("", false);
            }
        }

        private static void DrainQuietly(Task<BoundedRead> read)
        {
            try { read?.Wait(StreamDrainMilliseconds); }
            catch (Exception) { }
        }

        private static string StripBom(string text)
        {
            return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }

        private static void Untrack(Process process)
        {
            if (process == null) return;
            lock (Gate) Active.Remove(process);
        }

        private static void Stop(Process process)
        {
            if (process == null) return;
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception) { }

            try { process.WaitForExit(2000); }
            catch (Exception) { }
        }

        private readonly struct BoundedRead
        {
            internal readonly string Text;
            internal readonly bool Exceeded;

            internal BoundedRead(string text, bool exceeded)
            {
                Text = text ?? "";
                Exceeded = exceeded;
            }
        }

        private sealed class StartLease
        {
            internal Process Process;
            internal bool StartCompleted;
        }
    }
}

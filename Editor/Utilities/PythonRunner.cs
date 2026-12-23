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

        internal PythonRunResult(PythonRunStatus status, int exitCode, string stdout, int processId)
        {
            Status = status;
            ExitCode = exitCode;
            Stdout = stdout ?? "";
            ProcessId = processId;
        }
    }

    [InitializeOnLoad]
    internal static class PythonRunner
    {
        private static readonly object Gate = new object();
        private static readonly List<Process> Active = new List<Process>();
        private static readonly Queue<Action> MainThreadWork = new Queue<Action>();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly int MainThreadId;
        private static int lastProcessId;

        static PythonRunner()
        {
            MainThreadId = Thread.CurrentThread.ManagedThreadId;
            EditorApplication.update += DrainMainThread;
            AssemblyReloadEvents.beforeAssemblyReload += KillAll;
            EditorApplication.quitting += KillAll;
        }

        internal static bool IsMainThread =>
            Thread.CurrentThread.ManagedThreadId == MainThreadId;

        internal static int ActiveCount
        {
            get { lock (Gate) return Active.Count; }
        }

        internal static int LastProcessId
        {
            get { lock (Gate) return lastProcessId; }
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
            Process[] snapshot;
            lock (Gate) snapshot = Active.ToArray();
            foreach (var process in snapshot)
                Stop(process);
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
            int processId = 0;
            try
            {
                process = new Process { StartInfo = start, EnableRaisingEvents = true };
                if (!process.Start())
                    return new PythonRunResult(PythonRunStatus.StartFailed, -1, "", 0);

                processId = process.Id;
                lock (Gate) lastProcessId = processId;
                Track(process);

                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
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

                string stdout = ReadCompleted(stdoutTask);
                ReadCompleted(stderrTask);
                int exitCode = process.HasExited ? process.ExitCode : -1;
                if (status == PythonRunStatus.Completed && cancellationToken.IsCancellationRequested)
                    status = PythonRunStatus.Cancelled;
                return new PythonRunResult(status, exitCode, stdout, processId);
            }
            catch (Exception)
            {
                Stop(process);
                return new PythonRunResult(
                    cancellationToken.IsCancellationRequested
                        ? PythonRunStatus.Cancelled
                        : PythonRunStatus.StartFailed,
                    -1, "", processId);
            }
            finally
            {
                Untrack(process);
                process?.Dispose();
            }
        }

        private static string ReadCompleted(Task<string> read)
        {
            try
            {
                if (!read.Wait(5000))
                    return "";
                return StripBom(read.Result ?? "");
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string StripBom(string text)
        {
            return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }

        private static void Track(Process process)
        {
            lock (Gate) Active.Add(process);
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
    }
}

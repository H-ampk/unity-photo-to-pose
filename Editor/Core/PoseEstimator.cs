using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor.PackageManager;

[assembly: InternalsVisibleTo("PhotoToPose.Editor.Tests")]

namespace PhotoToPose.Editor
{
    internal static class PoseEstimator
    {
        // Json.NET accepts extensions such as comments, single quotes, octal and trailing commas.
        // Restrict tokens before letting Json.NET handle structure and decoded key equality.
        private static readonly Regex Tokens = new Regex(
            @"\A(?>[ \t\r\n]+|[{}\[\]:]|,(?![ \t\r\n]*[}\]])|" +
            @"""(?>[a-zA-Z_]+|\\u[0-9a-fA-F]{4})*""|" +
            @"-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?(?=[ \t\r\n,}\]]))*\z");

        // Tokens already checked JSON syntax. Keep the original digits before Json.NET rounds them.
        private static readonly Regex NumericProperty = new Regex(
            @"""(?<key>[^""]+)""\s*:\s*(?<minus>-?)(?<whole>[0-9]+)" +
            @"(?:\.(?<fraction>[0-9]+))?(?:[eE](?<exponent>[+-]?[0-9]+))?");

        // Exact integer value of (2^24 - 1) * 2^104.
        private const string FloatMaxDigits = "340282346638528859811704183484516925440";

        private static bool HasValidLandmarkNumbers(string json)
        {
            foreach (Match match in NumericProperty.Matches(json))
            {
                var parts = match.Groups;
                string key = Regex.Unescape(parts["key"].Value);
                bool confidence = key == "visibility" || key == "presence";
                if (!confidence && key != "x" && key != "y" && key != "z")
                    continue;

                string fraction = parts["fraction"].Value;
                string digits = (parts["whole"].Value + fraction).TrimStart('0');
                if (digits.Length == 0)
                    continue;
                if (confidence && parts["minus"].Length != 0)
                    return false;

                int exponent = 0;
                if (parts["exponent"].Success && !int.TryParse(parts["exponent"].Value,
                    NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                    return false;
                string limit = confidence ? "1" : FloatMaxDigits;
                long order = (long)exponent + digits.Length - fraction.Length - 1;
                // Below 1e-46 even rounding to the smallest nonzero float is impossible.
                if (order < -46 || order > limit.Length - 1)
                    return false;

                // Equal orders align the leading digits. Ignore insignificant trailing zeros.
                if (order == limit.Length - 1 &&
                    string.CompareOrdinal(digits.TrimEnd('0'), limit.TrimEnd('0')) > 0)
                    return false;
            }
            return true;
        }

        internal static bool TryParse(string json, out PoseData pose, out string errorCode)
        {
            pose = null;
            errorCode = "INVALID_RESPONSE";
            if (string.IsNullOrWhiteSpace(json) || !Tokens.IsMatch(json) || !HasValidLandmarkNumbers(json))
                return false;

            JObject root;
            try
            {
                using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 3 };
                root = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if (reader.Read())
                    return false;
            }
            catch (JsonException)
            {
                return false;
            }

            var token = root["schemaVersion"];
            if (token?.Type != JTokenType.Integer || ((double)token != 1 && (double)token != 2))
                return false;
            int version = (int)token;

            if (root["errorCode"] != null)
            {
                if (root.Count == 2 && root["errorCode"] is JValue error && error.Value is string code &&
                    (code == "NO_PERSON" || code == "INVALID_IMAGE" || code == "MODEL_ERROR"))
                    errorCode = code;
                return false;
            }

            if (root.Count != (version == 1 ? 2 : 3) ||
                !(root["worldLandmarks"] is JArray points) || points.Count != PoseData.LandmarkCount)
                return false;

            var landmarks = new PoseData.Landmark[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                if (!(points[i] is JObject point) || point.Count != 5 ||
                    !TryNumber(point["x"], out float x) ||
                    !TryNumber(point["y"], out float y) ||
                    !TryNumber(point["z"], out float z) ||
                    !TryNumber(point["visibility"], out float visibility, true) ||
                    !TryNumber(point["presence"], out float presence, true))
                    return false;

                landmarks[i] = new PoseData.Landmark(x, y, z, visibility, presence);
            }

            PoseData.ImageLandmark[] image = null;
            if (version == 2)
            {
                if (!(root["imageLandmarks"] is JArray pixels) || pixels.Count != PoseData.LandmarkCount)
                    return false;
                image = new PoseData.ImageLandmark[pixels.Count];
                for (int i = 0; i < pixels.Count; i++)
                {
                    if (!(pixels[i] is JObject point) || point.Count != 4 ||
                        !TryNumber(point["x"], out float x) ||
                        !TryNumber(point["y"], out float y) ||
                        !TryNumber(point["visibility"], out float visibility, true) ||
                        !TryNumber(point["presence"], out float presence, true))
                        return false;
                    image[i] = new PoseData.ImageLandmark(x, y, visibility, presence);
                }
            }

            pose = new PoseData(version, landmarks, image);
            errorCode = null;
            return true;
        }

        private static bool TryNumber(JToken token, out float value, bool confidence = false)
        {
            value = 0;
            if (token?.Type != JTokenType.Float && token?.Type != JTokenType.Integer)
                return false;

            double number = (double)token;
            if (double.IsNaN(number) || number < -float.MaxValue || number > float.MaxValue ||
                (confidence && (number < 0 || number > 1)))
                return false;

            value = (float)number;
            return number == 0 || value != 0;
        }

        internal const double DefaultTimeoutSeconds = 60;
        private static readonly object EstimateGate = new object();
        private static int nextRequestId;
        private static int activeRequestId;
        private static CancellationTokenSource activeRun;

        // Result priority: a superseded request is STALE even when it was also cancelled.
        // CANCELLED applies only while that request is still the active one.
        internal static Action TestHoldAfterRun;
        internal static Action TestHoldBeforeMainThreadPost;

        internal static void ResetTestHooks()
        {
            TestHoldAfterRun = null;
            TestHoldBeforeMainThreadPost = null;
        }

        internal static string ResolveEstimatorScript()
        {
            var package = PackageInfo.FindForAssembly(typeof(PoseEstimator).Assembly);
            if (package == null || string.IsNullOrEmpty(package.resolvedPath))
                return null;
            return Path.Combine(package.resolvedPath, "Python~", "estimate_pose.py");
        }

        internal static string ResolveEstimatorScript(string scriptPath)
        {
            return string.IsNullOrWhiteSpace(scriptPath) ? ResolveEstimatorScript() : scriptPath;
        }

        internal static void CancelEstimate()
        {
            CancellationTokenSource run;
            lock (EstimateGate) run = activeRun;
            try { run?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        // Drop the current request so a late completion is STALE even if it also cancelled.
        internal static void InvalidateEstimate()
        {
            CancellationTokenSource run;
            lock (EstimateGate)
            {
                activeRequestId = ++nextRequestId;
                run = activeRun;
                activeRun = null;
            }
            try { run?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        internal static Task<PoseEstimateResult> EstimateAsync(
            string pythonExecutable,
            string imagePath,
            string modelPath,
            CancellationToken cancellationToken = default,
            double timeoutSeconds = DefaultTimeoutSeconds,
            string scriptPath = null)
        {
            if (!PythonRunner.IsMainThread)
                throw new InvalidOperationException("EstimateAsync must start on the main thread.");

            int requestId;
            CancellationTokenSource linked;
            lock (EstimateGate)
            {
                try { activeRun?.Cancel(); }
                catch (ObjectDisposedException) { }
                requestId = ++nextRequestId;
                activeRequestId = requestId;
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                activeRun = linked;
            }

            string script = ResolveEstimatorScript(scriptPath);
            var completion = new TaskCompletionSource<PoseEstimateResult>();
            _ = EstimateCore(requestId, pythonExecutable, script, imagePath, modelPath,
                timeoutSeconds, linked, completion);
            return completion.Task;
        }

        private static async Task EstimateCore(
            int requestId,
            string pythonExecutable,
            string scriptPath,
            string imagePath,
            string modelPath,
            double timeoutSeconds,
            CancellationTokenSource linked,
            TaskCompletionSource<PoseEstimateResult> completion)
        {
            PoseEstimateResult result;
            CancellationToken token = default;
            try
            {
                token = linked.Token;
                if (string.IsNullOrWhiteSpace(pythonExecutable) ||
                    string.IsNullOrWhiteSpace(scriptPath) ||
                    !File.Exists(scriptPath))
                {
                    result = PoseEstimateResult.Fail("PROCESS_ERROR", requestId);
                }
                else
                {
                    var timeout = TimeSpan.FromSeconds(
                        timeoutSeconds > 0 ? timeoutSeconds : DefaultTimeoutSeconds);
                    var arguments = new List<string>
                    {
                        scriptPath,
                        "--image", imagePath ?? "",
                        "--model", modelPath ?? "",
                        "--schema-version", "2"
                    };
                    var run = await PythonRunner.RunAsync(
                        pythonExecutable, arguments, timeout, token).ConfigureAwait(false);
                    result = Interpret(run, requestId);
                }
            }
            catch (Exception)
            {
                result = PoseEstimateResult.Fail(
                    IsCancelled(token) ? "CANCELLED" : "PROCESS_ERROR", requestId);
            }

            try
            {
                Hold(TestHoldAfterRun);
                result = FinalizeResult(requestId, result, token);
                Hold(TestHoldBeforeMainThreadPost);
            }
            catch (Exception)
            {
                result = FinalizeResult(
                    requestId,
                    PoseEstimateResult.Fail("PROCESS_ERROR", requestId),
                    token);
            }

            PythonRunner.Post(() => CompleteOnMainThread(requestId, result, token, linked, completion));
        }

        private static void CompleteOnMainThread(
            int requestId,
            PoseEstimateResult result,
            CancellationToken token,
            CancellationTokenSource linked,
            TaskCompletionSource<PoseEstimateResult> completion)
        {
            try
            {
                completion.TrySetResult(FinalizeResult(requestId, result, token));
            }
            catch (Exception)
            {
                completion.TrySetResult(PoseEstimateResult.Fail(
                    IsCurrent(requestId) ? "PROCESS_ERROR" : "STALE",
                    requestId,
                    !IsCurrent(requestId)));
            }
            finally
            {
                try { linked.Dispose(); }
                catch (Exception) { }
                lock (EstimateGate)
                {
                    if (activeRun == linked)
                        activeRun = null;
                }
            }
        }

        private static PoseEstimateResult FinalizeResult(
            int requestId,
            PoseEstimateResult result,
            CancellationToken token)
        {
            if (!IsCurrent(requestId))
                return PoseEstimateResult.Fail("STALE", requestId, true);
            if (IsCancelled(token))
                return PoseEstimateResult.Fail("CANCELLED", requestId);
            return result ?? PoseEstimateResult.Fail("PROCESS_ERROR", requestId);
        }

        private static bool IsCancelled(CancellationToken token)
        {
            try { return token.IsCancellationRequested; }
            catch (ObjectDisposedException) { return true; }
        }

        private static void Hold(Action hold)
        {
            try { hold?.Invoke(); }
            catch (Exception) { }
        }

        private static bool IsCurrent(int requestId)
        {
            lock (EstimateGate) return activeRequestId == requestId;
        }

        private static PoseEstimateResult Interpret(PythonRunResult run, int requestId)
        {
            if (run.Status == PythonRunStatus.Cancelled)
                return PoseEstimateResult.Fail("CANCELLED", requestId);
            if (run.Status == PythonRunStatus.TimedOut)
                return PoseEstimateResult.Fail("TIMEOUT", requestId);
            if (run.Status == PythonRunStatus.StartFailed)
                return PoseEstimateResult.Fail("PROCESS_ERROR", requestId);
            if (run.StdoutExceeded)
                return PoseEstimateResult.Fail("INVALID_RESPONSE", requestId);

            bool parsed = TryParse(run.Stdout, out var pose, out var errorCode);
            if (!HasSchemaVersion2(run.Stdout))
                return PoseEstimateResult.Fail("INVALID_RESPONSE", requestId);

            if (parsed)
            {
                if (run.ExitCode == 0 && pose.SchemaVersion == 2 && pose.HasImageLandmarks)
                    return PoseEstimateResult.Ok(pose, requestId);
                return PoseEstimateResult.Fail("INVALID_RESPONSE", requestId);
            }

            if (run.ExitCode != 0 &&
                (errorCode == "NO_PERSON" || errorCode == "INVALID_IMAGE" || errorCode == "MODEL_ERROR"))
                return PoseEstimateResult.Fail(errorCode, requestId);

            return PoseEstimateResult.Fail("INVALID_RESPONSE", requestId);
        }

        private static bool HasSchemaVersion2(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || !Tokens.IsMatch(json))
                return false;
            try
            {
                using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 3 };
                var root = JObject.Load(reader);
                var token = root["schemaVersion"];
                return token?.Type == JTokenType.Integer && (double)token == 2;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}

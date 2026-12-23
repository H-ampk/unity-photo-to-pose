namespace PhotoToPose.Editor
{
    internal sealed class PoseEstimateResult
    {
        internal bool Success { get; }
        internal PoseData Pose { get; }
        internal string ErrorCode { get; }
        internal int RequestId { get; }
        internal bool Discarded { get; }

        internal PoseEstimateResult(bool success, PoseData pose, string errorCode, int requestId, bool discarded)
        {
            Success = success;
            Pose = pose;
            ErrorCode = errorCode;
            RequestId = requestId;
            Discarded = discarded;
        }

        internal static PoseEstimateResult Ok(PoseData pose, int requestId) =>
            new PoseEstimateResult(true, pose, null, requestId, false);

        internal static PoseEstimateResult Fail(string errorCode, int requestId, bool discarded = false) =>
            new PoseEstimateResult(false, null, errorCode, requestId, discarded);
    }
}

namespace CharliVision;

public readonly record struct FramePacingSample(int Samples, double MeanMs, double MedianMs, double P95Ms, double P99Ms, double MaxMs, long EstimatedMisses);

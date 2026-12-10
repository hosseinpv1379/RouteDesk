namespace RouteDesk.Core;

public sealed record TunnelProbeSummary(int Attempts, int Successes, double? AverageMilliseconds,
    double? JitterMilliseconds)
{
    public double FailurePercent => Attempts == 0 ? 0 : (Attempts - Successes) * 100d / Attempts;

    public static TunnelProbeSummary From(int attempts, IEnumerable<double> successfulRoundTrips)
    {
        if (attempts < 1) throw new ArgumentOutOfRangeException(nameof(attempts));
        double[] samples = successfulRoundTrips.Where(value => double.IsFinite(value) && value >= 0).ToArray();
        if (samples.Length > attempts) throw new ArgumentException("More successful probes than attempts.", nameof(successfulRoundTrips));
        double? average = samples.Length == 0 ? null : samples.Average();
        double? jitter = samples.Length < 2 ? null :
            samples.Zip(samples.Skip(1), (left, right) => Math.Abs(right - left)).Average();
        return new(attempts, samples.Length, average, jitter);
    }
}

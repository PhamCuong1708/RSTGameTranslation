using System;
using RSTGameTranslation.Learning.Core.SRS;
using Xunit;

namespace RST.Learning.Core.Tests;

/// <summary>
/// Verifies Fsrs5Scheduler against the official FSRS-5 specification and default 19-weight vector
/// published by open-spaced-repetition/fsrs4anki (v5.0) and open-spaced-repetition/py-fsrs:
/// w = [0.40255, 1.18385, 3.173, 15.69105, 7.1949, 0.5345, 1.4604, 0.0046,
///      1.54575, 0.1192, 1.01925, 1.9395, 0.11, 0.29605, 2.2698, 0.2315,
///      2.9898, 0.51655, 0.6621], desired_retention = 0.90.
/// </summary>
public sealed class Fsrs5SchedulerTests
{
    private readonly Fsrs5Scheduler _fsrs = new();

    [Fact]
    public void DefaultWeights_MatchOfficialFsrs5ReferenceVectors()
    {
        // Initial stability S0(G) = w[G-1]
        Assert.Equal(0.40255, _fsrs.InitStability(ReviewRating.Again), precision: 5);
        Assert.Equal(1.18385, _fsrs.InitStability(ReviewRating.Hard), precision: 5);
        Assert.Equal(3.17300, _fsrs.InitStability(ReviewRating.Good), precision: 5);
        Assert.Equal(15.69105, _fsrs.InitStability(ReviewRating.Easy), precision: 5);

        // Initial difficulty D0(G) = clamp(w4 - exp(w5 * (G - 1)) + 1, 1, 10)
        // Expected values from FSRS-5 reference formula:
        // Again (G=1): 7.1949 - 1 + 1 = 7.1949
        // Hard  (G=2): 7.1949 - exp(0.5345) + 1 = 6.488306...
        // Good  (G=3): 7.1949 - exp(1.0690) + 1 = 5.282434...
        // Easy  (G=4): 7.1949 - exp(1.6035) + 1 = 3.224501...
        Assert.Equal(7.1949, _fsrs.InitDifficulty(ReviewRating.Again), precision: 4);
        Assert.Equal(6.4883, _fsrs.InitDifficulty(ReviewRating.Hard), precision: 4);
        Assert.Equal(5.2824, _fsrs.InitDifficulty(ReviewRating.Good), precision: 4);
        Assert.Equal(3.2245, _fsrs.InitDifficulty(ReviewRating.Easy), precision: 4);

        // Core FSRS-5 forgetting curve invariant: R(t = S, S) == 0.90 exactly
        Assert.Equal(0.90, _fsrs.ForgettingCurve(3.173, 3.173), precision: 6);
        Assert.Equal(0.90, _fsrs.ForgettingCurve(15.69105, 15.69105), precision: 6);

        // Next interval at desired_retention = 0.90: round(S)
        Assert.Equal(3, _fsrs.NextIntervalDays(3.173));
        Assert.Equal(16, _fsrs.NextIntervalDays(15.69105));
    }

    [Fact]
    public void ReviewRatings_ProduceMonotonicallyIncreasingDueDates()
    {
        var t0 = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
        var newCard = FsrsCardState.CreateNew(t0);

        // First review from New
        var firstGood = _fsrs.Schedule(newCard, ReviewRating.Good, t0);
        Assert.Equal(3, firstGood.ScheduledDays);
        Assert.Equal(CardState.Review, firstGood.NextCard.State);

        // Second review on due date (t0 + 3 days): preview all 4 ratings
        var t1 = firstGood.NextCard.DueUtc;
        var previews = _fsrs.PreviewAllRatings(firstGood.NextCard, t1);

        Assert.True(previews[ReviewRating.Again].NextCard.DueUtc < previews[ReviewRating.Hard].NextCard.DueUtc);
        Assert.True(previews[ReviewRating.Hard].NextCard.DueUtc <= previews[ReviewRating.Good].NextCard.DueUtc);
        Assert.True(previews[ReviewRating.Good].NextCard.DueUtc < previews[ReviewRating.Easy].NextCard.DueUtc);

        // Recall stability grows on Good/Easy and drops on Again
        Assert.True(previews[ReviewRating.Again].NextCard.Stability < firstGood.NextCard.Stability);
        Assert.True(previews[ReviewRating.Good].NextCard.Stability > firstGood.NextCard.Stability);
        Assert.True(previews[ReviewRating.Easy].NextCard.Stability > previews[ReviewRating.Good].NextCard.Stability);
    }
}

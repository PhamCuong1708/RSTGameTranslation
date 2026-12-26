using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.SRS;

/// <summary>
/// Pure C# implementation of FSRS-5 (Free Spaced Repetition Scheduler v5)
/// following the official open-spaced-repetition/fsrs4anki &amp; py-fsrs specification.
/// Uses the 19 standard FSRS-5 default weights (w0..w18) with desired retention = 0.90.
/// </summary>
public sealed class Fsrs5Scheduler
{
    public const string AlgorithmVersion = "FSRS-5";

    /// <summary>
    /// Official FSRS-5 default parameter vector (19 weights, w[0]..w[18])
    /// from open-spaced-repetition/fsrs4anki v5.0 / py-fsrs.
    /// </summary>
    public static readonly double[] DefaultWeights =
    {
        0.40255, 1.18385, 3.173, 15.69105,
        7.1949, 0.5345, 1.4604, 0.0046,
        1.54575, 0.1192, 1.01925, 1.9395,
        0.11, 0.29605, 2.2698, 0.2315,
        2.9898, 0.51655, 0.6621
    };

    /// <summary>
    /// Mastery threshold for automatically graduating a vocabulary item from Learning -> Known:
    /// card in Review state, Stability >= 21 days, Reps >= 3, and rated Good or Easy.
    /// </summary>
    public const double MasteryStabilityDays = 21.0;
    public const int MasteryMinReps = 3;

    private const double Decay = -0.5;
    private const double Factor = 19.0 / 81.0;

    private readonly double[] _w;
    private readonly double _desiredRetention;
    private readonly int _maxIntervalDays;

    public Fsrs5Scheduler(FsrsParameters? parameters = null)
    {
        var p = parameters ?? new FsrsParameters(DefaultWeights);
        if (p.Weights == null || p.Weights.Length != 19)
            throw new ArgumentException("FSRS-5 requires exactly 19 weight parameters (w0..w18).", nameof(parameters));

        _w = (double[])p.Weights.Clone();
        _desiredRetention = Math.Clamp(p.DesiredRetention, 0.5, 0.99);
        _maxIntervalDays = Math.Max(1, p.MaximumIntervalDays);
    }

    public double InitStability(ReviewRating rating) =>
        Math.Max(_w[(int)rating - 1], 0.1);

    public double InitDifficulty(ReviewRating rating)
    {
        double d = _w[4] - Math.Exp(_w[5] * ((int)rating - 1)) + 1.0;
        return ClampDifficulty(d);
    }

    public double ForgettingCurve(double elapsedDays, double stability)
    {
        if (stability <= 0)
            return 0;

        return Math.Pow(1.0 + Factor * Math.Max(0, elapsedDays) / stability, Decay);
    }

    public int NextIntervalDays(double stability)
    {
        double raw = (stability / Factor) * (Math.Pow(_desiredRetention, 1.0 / Decay) - 1.0);
        int rounded = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, 1, _maxIntervalDays);
    }

    public double NextDifficulty(double currentDifficulty, ReviewRating rating)
    {
        double deltaD = -_w[6] * ((int)rating - 3);
        double damped = currentDifficulty + LinearDamping(deltaD, currentDifficulty);
        double next = MeanReversion(InitDifficulty(ReviewRating.Easy), damped);
        return ClampDifficulty(next);
    }

    public double ShortTermStability(double stability, ReviewRating rating) =>
        Math.Max(0.1, stability * Math.Exp(_w[17] * ((int)rating - 3 + _w[18])));

    public double NextRecallStability(double difficulty, double stability, double retrievability, ReviewRating rating)
    {
        double hardPenalty = rating == ReviewRating.Hard ? _w[15] : 1.0;
        double easyBonus = rating == ReviewRating.Easy ? _w[16] : 1.0;
        double growth = Math.Exp(_w[8])
            * (11.0 - difficulty)
            * Math.Pow(stability, -_w[9])
            * (Math.Exp((1.0 - retrievability) * _w[10]) - 1.0)
            * hardPenalty
            * easyBonus;
        return Math.Max(0.1, stability * (1.0 + growth));
    }

    public double NextForgetStability(double difficulty, double stability, double retrievability)
    {
        double next = _w[11]
            * Math.Pow(difficulty, -_w[12])
            * (Math.Pow(stability + 1.0, _w[13]) - 1.0)
            * Math.Exp((1.0 - retrievability) * _w[14]);
        return Math.Clamp(next, 0.1, Math.Max(0.1, stability));
    }

    public FsrsScheduleOutcome Schedule(FsrsCardState card, ReviewRating rating, DateTimeOffset nowUtc)
    {
        int elapsedDays = card.LastReviewUtc.HasValue
            ? Math.Max(0, (int)Math.Floor((nowUtc - card.LastReviewUtc.Value).TotalDays))
            : 0;

        if (card.State == CardState.New)
        {
            double s = InitStability(rating);
            double d = InitDifficulty(rating);
            int scheduledDays;
            DateTimeOffset due;
            CardState nextState;
            int lapses = card.Lapses;

            switch (rating)
            {
                case ReviewRating.Again:
                    scheduledDays = 0;
                    due = nowUtc.AddMinutes(1);
                    nextState = CardState.Learning;
                    break;
                case ReviewRating.Hard:
                    scheduledDays = 0;
                    due = nowUtc.AddMinutes(5);
                    nextState = CardState.Learning;
                    break;
                case ReviewRating.Good:
                    scheduledDays = NextIntervalDays(s);
                    due = nowUtc.AddDays(scheduledDays);
                    nextState = CardState.Review;
                    break;
                case ReviewRating.Easy:
                    scheduledDays = NextIntervalDays(s);
                    due = nowUtc.AddDays(scheduledDays);
                    nextState = CardState.Review;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(rating));
            }

            var next = new FsrsCardState(
                State: nextState,
                DueUtc: due,
                Stability: s,
                Difficulty: d,
                ElapsedDays: 0,
                ScheduledDays: scheduledDays,
                Reps: card.Reps + 1,
                Lapses: lapses,
                LastReviewUtc: nowUtc);

            return new FsrsScheduleOutcome(rating, next, elapsedDays, scheduledDays, Retrievability: 1.0);
        }

        double retrievability = ForgettingCurve(elapsedDays, card.Stability);
        double nextD = NextDifficulty(card.Difficulty, rating);
        double nextS;
        CardState stateAfter;
        int nextLapses = card.Lapses;
        int nextDays;
        DateTimeOffset nextDue;

        if (rating == ReviewRating.Again)
        {
            nextS = elapsedDays == 0
                ? ShortTermStability(card.Stability, rating)
                : NextForgetStability(card.Difficulty, card.Stability, retrievability);
            stateAfter = card.State == CardState.Review ? CardState.Relearning : CardState.Learning;
            if (card.State == CardState.Review)
                nextLapses++;
            nextDays = 0;
            nextDue = nowUtc.AddMinutes(5);
        }
        else
        {
            nextS = elapsedDays == 0
                ? ShortTermStability(card.Stability, rating)
                : NextRecallStability(card.Difficulty, card.Stability, retrievability, rating);
            stateAfter = CardState.Review;

            // Ensure monotonic ordering: Hard <= Good <= Easy when intervals collide on low stability
            int rawDays = NextIntervalDays(nextS);
            if (rating == ReviewRating.Hard)
            {
                int goodDays = NextIntervalDays(elapsedDays == 0
                    ? ShortTermStability(card.Stability, ReviewRating.Good)
                    : NextRecallStability(card.Difficulty, card.Stability, retrievability, ReviewRating.Good));
                nextDays = Math.Min(rawDays, Math.Max(1, goodDays));
            }
            else if (rating == ReviewRating.Easy)
            {
                int goodDays = NextIntervalDays(elapsedDays == 0
                    ? ShortTermStability(card.Stability, ReviewRating.Good)
                    : NextRecallStability(card.Difficulty, card.Stability, retrievability, ReviewRating.Good));
                nextDays = Math.Max(rawDays, goodDays + 1);
            }
            else
            {
                nextDays = rawDays;
            }

            nextDue = nowUtc.AddDays(nextDays);
        }

        var updated = new FsrsCardState(
            State: stateAfter,
            DueUtc: nextDue,
            Stability: nextS,
            Difficulty: nextD,
            ElapsedDays: elapsedDays,
            ScheduledDays: nextDays,
            Reps: card.Reps + 1,
            Lapses: nextLapses,
            LastReviewUtc: nowUtc);

        return new FsrsScheduleOutcome(rating, updated, elapsedDays, nextDays, retrievability);
    }

    public IReadOnlyDictionary<ReviewRating, FsrsScheduleOutcome> PreviewAllRatings(FsrsCardState card, DateTimeOffset nowUtc) =>
        new Dictionary<ReviewRating, FsrsScheduleOutcome>
        {
            [ReviewRating.Again] = Schedule(card, ReviewRating.Again, nowUtc),
            [ReviewRating.Hard] = Schedule(card, ReviewRating.Hard, nowUtc),
            [ReviewRating.Good] = Schedule(card, ReviewRating.Good, nowUtc),
            [ReviewRating.Easy] = Schedule(card, ReviewRating.Easy, nowUtc),
        };

    public static bool HasReachedMastery(FsrsCardState card, ReviewRating lastRating) =>
        card.State == CardState.Review &&
        lastRating >= ReviewRating.Good &&
        card.Reps >= MasteryMinReps &&
        card.Stability >= MasteryStabilityDays;

    public static string FormatInterval(FsrsScheduleOutcome outcome, DateTimeOffset nowUtc)
    {
        if (outcome.ScheduledDays >= 1)
            return $"{outcome.ScheduledDays} ngày";

        int minutes = Math.Max(1, (int)Math.Round((outcome.NextCard.DueUtc - nowUtc).TotalMinutes));
        return $"{minutes} phút";
    }

    private double MeanReversion(double init, double current) =>
        _w[7] * init + (1.0 - _w[7]) * current;

    private static double LinearDamping(double deltaD, double oldD) =>
        deltaD * (10.0 - oldD) / 9.0;

    private static double ClampDifficulty(double d) => Math.Clamp(d, 1.0, 10.0);
}

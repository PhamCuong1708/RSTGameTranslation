using System;

namespace RSTGameTranslation.Learning.Core.SRS;

public enum CardState
{
    New = 0,
    Learning = 1,
    Review = 2,
    Relearning = 3
}

public enum ReviewRating
{
    Again = 1,
    Hard = 2,
    Good = 3,
    Easy = 4
}

public sealed record FsrsCardState(
    CardState State,
    DateTimeOffset DueUtc,
    double Stability,
    double Difficulty,
    int ElapsedDays,
    int ScheduledDays,
    int Reps,
    int Lapses,
    DateTimeOffset? LastReviewUtc)
{
    public static FsrsCardState CreateNew(DateTimeOffset nowUtc) => new(
        State: CardState.New,
        DueUtc: nowUtc,
        Stability: 0,
        Difficulty: 0,
        ElapsedDays: 0,
        ScheduledDays: 0,
        Reps: 0,
        Lapses: 0,
        LastReviewUtc: null);
}

public sealed record FsrsScheduleOutcome(
    ReviewRating Rating,
    FsrsCardState NextCard,
    int ElapsedDays,
    int ScheduledDays,
    double Retrievability);

public sealed record FsrsParameters(
    double[] Weights,
    double DesiredRetention = 0.9,
    int MaximumIntervalDays = 36500);

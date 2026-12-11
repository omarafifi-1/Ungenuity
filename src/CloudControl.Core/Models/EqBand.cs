namespace CloudControl.Core.Models;

public sealed record EqBand(double FrequencyHz, double GainDb, double QFactor = 1.41);

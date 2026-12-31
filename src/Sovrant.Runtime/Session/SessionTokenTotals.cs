namespace Sovrant.Runtime.Session;

/// <summary>Input and output tokens recorded for one conversation.</summary>
public readonly record struct SessionTokenTotals(long Input, long Output);

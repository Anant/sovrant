namespace Sovrant.Api.Ui;

/// <summary>Words on the card shown when a reply fails, the same in both apps.</summary>
public static class ReplyErrorText
{
    public const string TryAgain = "Try again";

    /// <param name="textArrived">Whether part of the reply is on screen above the card.</param>
    public static string Title(bool textArrived) => textArrived ? "The reply stopped early" : "Request failed";

    /// <inheritdoc cref="Title"/>
    public static string Detail(string reason, bool textArrived) =>
        textArrived ? $"{reason} What arrived is kept above." : reason;
}

using Spectre.Console;

namespace Sovrant.Cli;

/// <summary>How setup talks to the person. A terminal in the command line; a script in tests.</summary>
internal interface ISetupPrompts
{
    void Say(string line);

    /// <summary>A line of text, or a secret that is not shown as it is typed.</summary>
    Task<string> AskAsync(string label, bool secret, CancellationToken ct);

    /// <summary>One of <paramref name="choices"/>, or <c>null</c> when the person presses Esc.</summary>
    Task<T?> ChooseAsync<T>(string title, IReadOnlyList<T> choices, Func<T, string> label, CancellationToken ct)
        where T : class;
}

internal sealed class TerminalSetupPrompts : ISetupPrompts
{
    public void Say(string line) => AnsiConsole.WriteLine(line);

    public async Task<string> AskAsync(string label, bool secret, CancellationToken ct)
    {
        var prompt = new TextPrompt<string>($"  {Markup.Escape(label)}:").AllowEmpty();
        if (secret)
            prompt.Secret();
        return (await prompt.ShowAsync(AnsiConsole.Console, ct).ConfigureAwait(false)).Trim();
    }

    public async Task<T?> ChooseAsync<T>(string title, IReadOnlyList<T> choices, Func<T, string> label, CancellationToken ct)
        where T : class
    {
        var cancelled = false;
        var prompt = new SelectionPrompt<object>()
            .Title(Markup.Escape(title))
            .PageSize(12)
            .EnableSearch()
            .UseConverter(item => Markup.Escape(label((T)item)))
            .AddCancelResult(() =>
            {
                cancelled = true;
                return choices[0];
            })
            .AddChoices(choices);
        var picked = await prompt.ShowAsync(AnsiConsole.Console, ct).ConfigureAwait(false);
        return cancelled ? null : (T)picked;
    }
}

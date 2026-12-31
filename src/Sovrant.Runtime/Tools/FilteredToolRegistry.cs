using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Runtime.Tools;

/// <summary>
/// Decorator over <see cref="IToolRegistry"/> that restricts visibility to a set of allowed tools.
/// Tools not in the allowed set are hidden from <see cref="GetDefinitions"/> and blocked by
/// <see cref="TryGetHandler"/>.
/// </summary>
public sealed class FilteredToolRegistry : IToolRegistry
{
    private readonly IToolRegistry _inner;
    private readonly IReadOnlySet<string> _allowedTools;
    private readonly Func<string, bool>? _alsoAllowed;

    /// <param name="inner">The tools to choose from.</param>
    /// <param name="allowedTools">The names that stay.</param>
    /// <param name="alsoAllowed">Other names that stay, asked each time because they can change; null for none.</param>
    public FilteredToolRegistry(IToolRegistry inner, IReadOnlySet<string> allowedTools, Func<string, bool>? alsoAllowed = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(allowedTools);
        _inner = inner;
        _allowedTools = allowedTools;
        _alsoAllowed = alsoAllowed;
    }

    // Phase 169: every agent can read the Library, whatever its list says.
    private bool IsAllowed(string name) => _allowedTools.Contains(name) || name is "LibrarySearch" or "LibraryRead" || _alsoAllowed?.Invoke(name) == true;

    /// <inheritdoc/>
    public IReadOnlyList<ToolDefinition> GetDefinitions() =>
        _inner.GetDefinitions().Where(d => IsAllowed(d.Name)).ToList();

    /// <inheritdoc/>
    public bool TryGetHandler(string name, out Func<JsonElement, CancellationToken, Task<string>>? handler)
    {
        if (!IsAllowed(name))
        {
            handler = null;
            return false;
        }

        return _inner.TryGetHandler(name, out handler);
    }

    /// <inheritdoc/>
    public void Register(ToolDefinition definition, Func<JsonElement, CancellationToken, Task<string>> handler) =>
        _inner.Register(definition, handler);
}

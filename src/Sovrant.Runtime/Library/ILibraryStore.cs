namespace Sovrant.Runtime.Library;

/// <summary>Keeps Library items and their text. It applies no permissions: go through <see cref="ILibraryService"/>.</summary>
public interface ILibraryStore
{
    /// <summary>Adds or replaces an item. Null <paramref name="sections"/> keeps the text it has.</summary>
    Task SaveAsync(LibraryItem item, IReadOnlyList<LibrarySection>? sections, CancellationToken ct = default);

    Task<LibraryItem?> GetAsync(string itemId, CancellationToken ct = default);

    Task<IReadOnlyList<LibraryItem>> ListAsync(string workspaceId, CancellationToken ct = default);

    Task<bool> DeleteAsync(string itemId, CancellationToken ct = default);

    /// <summary>The item's whole text.</summary>
    Task<string> GetTextAsync(string itemId, CancellationToken ct = default);

    /// <summary>Passages from <paramref name="fromSeq"/> on, in order.</summary>
    Task<IReadOnlyList<LibraryHit>> ReadAsync(LibraryItem item, int fromSeq, int count, CancellationToken ct = default);

    /// <summary>The passages that match best, among the items the filter allows and that aren't Off.</summary>
    Task<IReadOnlyList<LibraryHit>> SearchAsync(LibraryFilter filter, string query, int limit, CancellationToken ct = default);
}

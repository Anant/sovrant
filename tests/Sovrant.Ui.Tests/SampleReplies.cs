namespace Sovrant.Ui.Tests;

/// <summary>Replies that both apps must show alike (docs/design, "Chat upgrade").</summary>
internal static class SampleReplies
{
    public const string Full = """
        ## Price calculation

        Each tier charges only for the units that fall **inside it**, so *crossing* a limit never
        raises the ~~old~~ price. See `Price()` and [the docs](https://example.com/docs).

        1. **Find** the tier
        2. Multiply by *its* rate
           - nested `code` item

        - [x] done
        - [ ] open

        | Tier | **Price** |
        |:-----|----:|
        | One | `1.50` |
        | Two | **0.90** |

        ```csharp
        // Price for one month
        public decimal Price(int units)
        {
            return units * 1.5m; // **not bold**
        }
        ```

        > A **quote** with 3 * 4 = 12

        ### Next

        That is all.
        """;

    /// <summary>Marks a reader must never see, at any moment, in text outside code.</summary>
    public static readonly string[] RawMarks = ["**", "~~", "`", "#", "|", "](", "[x", "[ ]", "---", ":--"];
}

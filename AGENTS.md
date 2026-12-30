# Working on Sovrant

Notes for coding agents and contributors. [CONTRIBUTING.md](CONTRIBUTING.md) has the branching model and coding standards.

## Rules

- Branch from `development` and open pull requests into `development`. `main` only takes releases.
- Build only features that have been designed in `docs/design/`.
- A maintainer approves every merge, and every release.
- Keep details of security holes out of commit messages, pull requests and release notes.

## Releasing

Do these in order.

1. **Update the changelog and docs** on `development`. Give the version its entry and release date in `CHANGELOG.md`, with upgrade notes. Check that `README.md` and `docs/` still match the code.
2. **Raise the version** in `Directory.Build.props`. In `LICENSE`, set the Change Date to the release day plus three years.
3. **Write the notes.** One text serves the pull request, the tag and the GitHub Release: what is new, upgrade notes, downloads and what was tested.
4. **Open a pull request from `development` into `main`** with that text. CI must pass on Linux, Windows and macOS, and the Release check must build and start the zips.
5. **Tag `main`** once the pull request is merged. The tag is `v` plus the version, annotated with the notes:

   ```bash
   git tag -a v1.2.3 --cleanup=verbatim -F notes.md
   git push origin v1.2.3
   ```

   Without `--cleanup=verbatim`, git drops the Markdown headings as comments.
6. **Check the downloads.** The tag starts [the Release workflow](.github/workflows/release.yml), which publishes the GitHub Release with the notes and these zips:

   | App | Linux x64 | Windows x64 | macOS (Apple silicon) |
   |---|---|---|---|
   | Web | `sovrant-web-<version>-linux-x64.zip` | `…-win-x64.zip` | `…-osx-arm64.zip` |
   | Desktop | `sovrant-desktop-…` | `…` | `…` |
   | Server | `sovrant-server-…` | `…` | `…` |
   | Command line | `sovrant-cli-…` | `…` | `…` |

   Each zip runs without installing .NET. `SHA256SUMS.txt` lists their checksums. The programs are not code-signed.

using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Sovrant.Runtime.Skills;

/// <summary>An optional virus scanner an admin connects. Throws to refuse.</summary>
public interface ISkillScanner
{
    Task ScanAsync(IReadOnlyList<SkillFile> files, CancellationToken ct = default);
}

/// <summary>
/// Sends each file to a ClamAV daemon (<c>SOVRANT_CLAMD=host:port</c>) with its INSTREAM command.
/// Without that setting nothing is scanned. A flagged file, or a scanner that can't be reached, refuses the skill.
/// </summary>
public sealed class ClamAvScanner(string? address) : ISkillScanner
{
    public async Task ScanAsync(IReadOnlyList<SkillFile> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (string.IsNullOrWhiteSpace(address))
            return;

        var colon = address.LastIndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !int.TryParse(address[(colon + 1)..], out var port))
            throw new SkillException("The virus scanner's address isn't set up correctly. Ask your admin to check SOVRANT_CLAMD.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            foreach (var file in files)
            {
                using var client = new TcpClient();
                await client.ConnectAsync(address[..colon], port, timeout.Token).ConfigureAwait(false);
                var stream = client.GetStream();
                await using var closing = stream.ConfigureAwait(false);
                await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token).ConfigureAwait(false);
                var length = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(length, file.Content.Length);
                if (file.Content.Length > 0)
                {
                    await stream.WriteAsync(length, timeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync(file.Content, timeout.Token).ConfigureAwait(false);
                }
                await stream.WriteAsync(new byte[4], timeout.Token).ConfigureAwait(false);

                using var reply = new MemoryStream();
                await stream.CopyToAsync(reply, timeout.Token).ConfigureAwait(false);
                var answer = Encoding.UTF8.GetString(reply.ToArray()).TrimEnd('\0', '\n');
                if (!answer.EndsWith(" OK", StringComparison.Ordinal))
                {
                    throw new SkillException(answer.EndsWith("FOUND", StringComparison.Ordinal)
                        ? $"The virus scanner flagged {file.Path}, so nothing was added."
                        : "The virus scanner couldn't check a file, so nothing was added.");
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new SkillException("The virus scanner can't be reached, so nothing was added. Ask your admin to check it.", ex);
        }
    }
}

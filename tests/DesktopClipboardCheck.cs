using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace JustCode;

internal sealed partial class DesktopWindow
{
    // Run only in the hidden synthetic RFB viewer. Never touch the Windows clipboard.
    private async Task ExerciseClipboard(Func<byte[], Task> feed, CancellationToken token)
    {
        if (ssh != null || !testingClipboard || transfer.Mode != TextMode.Both)
            throw new InvalidOperationException();
        const string sample = "中文 한글 日本語 🌐\nhttps://example.test/\nprint('ok')";
        uint sequence = 17;
        string? written = null;
        int reads = 0;
        var mock = new TextTransfer(() => sequence, () => { reads++; return sample; },
            text => { written = text; sequence++; });
        static void Require(bool success)
        {
            if (!success) throw new InvalidDataException();
        }
        mock.Select(TextMode.Off);
        mock.RequestCopy(true);
        Require(mock.ForPaste(true) == null && !mock.Receive(sample, true) && reads == 0);
        mock.Select(TextMode.ToServer);
        Require(mock.ForPaste(false) == null && reads == 0);
        Require(mock.ForPaste(true) == sample && reads == 1);
        mock.RequestCopy(true);
        Require(!mock.Receive(sample, true) && written == null);
        Require(mock.ForPaste(true) == null); // keep a copy made inside the desktop there
        mock.Select(TextMode.Both);
        Require(!mock.Receive("unsolicited", true));
        mock.RequestCopy(true);
        sequence++;
        Require(!mock.Receive("stale", true));
        mock.RequestCopy(true);
        Require(!mock.Receive("inactive", false));
        mock.RequestCopy(true);
        mock.Select(TextMode.Off);
        mock.Select(TextMode.Both);
        Require(!mock.Receive("revoked", true));
        mock.RequestCopy(true);
        try { mock.Receive(new string('汉', 50000), true); throw new InvalidOperationException(); }
        catch (InvalidDataException) { }
        Require(written == null);
        sequence++;
        transfer = mock;
        async Task<byte[]> NextClipboard(byte flag)
        {
            while (true)
            {
                byte[] packet = await input.Reader.ReadAsync(token);
                if (packet.Length < 12 || packet[0] != 6) continue;
                Require(packet[8] == flag && packet[11] == 1);
                Require(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4)) == 8 - packet.Length);
                return packet;
            }
        }
        byte[] capabilities = [3,0,0,0,255,255,255,248,31,0,0,1,0,4,0,0];
        byte[] notify = [3,0,0,0,255,255,255,252,8,0,0,1];
        async Task NoRequest()
        {
            // A caps response is a deterministic fence. A preceding request for
            // clipboard text (flag 2) would fail NextClipboard before this reply.
            await feed(notify);
            await feed(capabilities);
            var caps = await NextClipboard(31);
            Require(BinaryPrimitives.ReadInt32BigEndian(caps.AsSpan(12)) == 0);
        }
        await feed(capabilities);
        await NextClipboard(31);
        await NoRequest();
        foreach (var mode in new[] { TextMode.Off, TextMode.ToServer })
        {
            sharing.SelectedIndex = (int)mode;
            HandleClipboard("clip:copy");
            await NoRequest();
        }
        sharing.SelectedIndex = (int)TextMode.Both;
        HandleClipboard("clip:copy");
        sharing.SelectedIndex = (int)TextMode.Off;
        sharing.SelectedIndex = (int)TextMode.Both;
        await NoRequest();
        sequence++;
        PostClipboard(new { text = transfer.ForPaste(true) });
        await NextClipboard(8);
        await feed([3,0,0,0,255,255,255,252,2,0,0,1]);
        var response = await NextClipboard(16);
        string expected = sample.ReplaceLineEndings("\r\n");
        using (var packed = new MemoryStream(response, 12, response.Length - 12))
        using (var decoder = new ZLibStream(packed, CompressionMode.Decompress))
        {
            byte[] count = new byte[4];
            decoder.ReadExactly(count);
            byte[] bytes = Encoding.UTF8.GetBytes(expected + "\0");
            Require(BinaryPrimitives.ReadInt32BigEndian(count) == bytes.Length);
            byte[] result = new byte[bytes.Length];
            decoder.ReadExactly(result);
            Require(bytes.SequenceEqual(result));
        }
        response[0] = 3;
        HandleClipboard("clip:copy");
        await feed(notify);
        await NextClipboard(2);
        await NoRequest();
        await feed(response);
        while (written == null) await Task.Delay(30, token);
        Require(written == expected && !mock.Receive("duplicate", true) && mock.ForPaste(true) == null);
        await NoRequest();
        sharing.SelectedIndex = 0;
        Require(transfer.Mode == TextMode.Off);
        sharing.SelectedIndex = 1;
        Require(transfer.Mode == TextMode.ToServer);
    }
}

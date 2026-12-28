using System.Security.Cryptography;
using System.Text;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Tests;

/// <summary>End-to-end encryption between the host and a companion.</summary>
public class SecureChannelTests
{
    private static readonly DeviceKeys Host = DeviceKeys.Create();
    private static readonly DeviceKeys Phone = DeviceKeys.Create();

    private static CancellationToken Soon => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private static Func<HandshakeHello, string?> Admit(byte[] known, string? code = null) => hello =>
        hello.IsPairing ? code : hello.DevicePublicKey.AsSpan().SequenceEqual(known) ? "" : null;

    private static async Task<(SecureChannel Companion, SecureChannel Host, MemoryFrameChannel Wire)> Connected()
    {
        var (a, b) = MemoryFrameChannel.CreatePair();
        var accept = SecureChannel.AcceptAsync(b, Host, Admit(Phone.PublicKey), Soon);
        var companion = await SecureChannel.ConnectAsync(a, Phone, Host.PublicKey, Soon);
        return (companion, (await accept)!, a);
    }

    [Test]
    public async Task A_paired_device_and_its_host_talk_both_ways()
    {
        var (companion, host, _) = await Connected();

        await companion.SendAsync("watch"u8.ToArray(), Soon);
        (await host.ReceiveAsync(Soon)).Should().Equal("watch"u8.ToArray());
        await host.SendAsync("board"u8.ToArray(), Soon);
        await host.SendAsync("delta"u8.ToArray(), Soon);
        (await companion.ReceiveAsync(Soon)).Should().Equal("board"u8.ToArray());
        (await companion.ReceiveAsync(Soon)).Should().Equal("delta"u8.ToArray());
        host.PeerPublicKey.Should().Equal(Phone.PublicKey);
        companion.PeerPublicKey.Should().Equal(Host.PublicKey);
    }

    [Test]
    public async Task What_crosses_the_wire_is_only_ciphertext()
    {
        var (a, b) = MemoryFrameChannel.CreatePair();
        var seen = new List<byte[]>();
        a.OnSend = frame => { seen.Add(frame); return frame; };
        b.OnSend = frame => { seen.Add(frame); return frame; };
        var accept = SecureChannel.AcceptAsync(b, Host, Admit(Phone.PublicKey), Soon);
        var companion = await SecureChannel.ConnectAsync(a, Phone, Host.PublicKey, Soon);
        var host = (await accept)!;

        await companion.SendAsync(Encoding.UTF8.GetBytes("Reply: use the staging database"), Soon);
        await host.ReceiveAsync(Soon);
        await host.SendAsync(Encoding.UTF8.GetBytes("Permission: Bash rm -rf build"), Soon);
        await companion.ReceiveAsync(Soon);

        var all = string.Join("|", seen.Select(f => Encoding.UTF8.GetString(f)));
        all.Should().NotContain("staging").And.NotContain("Bash");
    }

    [Test]
    public async Task A_device_the_host_does_not_know_is_turned_away()
    {
        var stranger = DeviceKeys.Create();
        var (a, b) = MemoryFrameChannel.CreatePair();
        var accept = SecureChannel.AcceptAsync(b, Host, Admit(Phone.PublicKey), Soon);
        var connect = SecureChannel.ConnectAsync(a, stranger, Host.PublicKey, Soon);

        (await accept).Should().BeNull();
        await b.DisposeAsync();
        await FluentActions.Awaiting(() => connect).Should().ThrowAsync<HandshakeException>();
    }

    [Test]
    public async Task Someone_who_only_copied_a_device_public_key_cannot_read_the_host()
    {
        // The impostor sends the phone's public key, but has a private key of its own.
        var impostor = DeviceKeys.Create();
        var (a, b) = MemoryFrameChannel.CreatePair();
        a.OnSend = frame => frame.Length == 66 ? [.. frame[..34], .. Phone.PublicKey] : frame;
        var accept = SecureChannel.AcceptAsync(b, Host, Admit(Phone.PublicKey), Soon);

        await FluentActions.Awaiting(() => SecureChannel.ConnectAsync(a, impostor, Host.PublicKey, Soon))
            .Should().ThrowAsync<HandshakeException>().WithMessage("*didn't prove*");
        (await accept).Should().NotBeNull(); // The host answered, but nothing it sends can be read.
    }

    [Test]
    public async Task A_companion_will_not_talk_to_a_host_with_another_key()
    {
        var fake = DeviceKeys.Create();
        var (a, b) = MemoryFrameChannel.CreatePair();
        _ = SecureChannel.AcceptAsync(b, fake, _ => "", Soon);

        await FluentActions.Awaiting(() => SecureChannel.ConnectAsync(a, Phone, Host.PublicKey, Soon))
            .Should().ThrowAsync<HandshakeException>().WithMessage("*isn't the host*");
    }

    [Test]
    public async Task Pairing_works_with_the_right_code_however_it_is_typed()
    {
        var laptop = DeviceKeys.Create();
        var (a, b) = MemoryFrameChannel.CreatePair();
        var accept = SecureChannel.AcceptAsync(b, Host, Admit([], "K7QM-3XTP"), Soon);

        var companion = await SecureChannel.ConnectForPairingAsync(a, laptop, hostPublicKey: null, "k7qm 3xtp", Soon);
        var host = (await accept)!;

        companion.PeerPublicKey.Should().Equal(Host.PublicKey);
        host.PeerPublicKey.Should().Equal(laptop.PublicKey);
        await companion.SendAsync("hi"u8.ToArray(), Soon);
        (await host.ReceiveAsync(Soon)).Should().Equal("hi"u8.ToArray());
    }

    [Test]
    public async Task Pairing_with_a_wrong_code_fails_on_both_sides()
    {
        var laptop = DeviceKeys.Create();
        var (a, b) = MemoryFrameChannel.CreatePair();
        var accept = SecureChannel.AcceptAsync(b, Host, Admit([], "K7QM-3XTP"), Soon);

        await FluentActions.Awaiting(() => SecureChannel.ConnectForPairingAsync(a, laptop, Host.PublicKey, "K7QM-3XTQ", Soon))
            .Should().ThrowAsync<HandshakeException>().WithMessage("*code*");

        // The host can't read what the companion sends either.
        var host = (await accept)!;
        await a.SendAsync(new byte[40], Soon);
        await FluentActions.Awaiting(async () => await host.ReceiveAsync(Soon)).Should().ThrowAsync<CryptographicException>();
    }

    [Test]
    public async Task A_changed_frame_ends_the_connection()
    {
        var (companion, host, wire) = await Connected();
        wire.OnSend = frame => { frame[3] ^= 1; return frame; };

        await companion.SendAsync("approve"u8.ToArray(), Soon);

        await FluentActions.Awaiting(async () => await host.ReceiveAsync(Soon)).Should().ThrowAsync<CryptographicException>();
    }

    [Test]
    public async Task A_replayed_frame_ends_the_connection()
    {
        var (companion, host, wire) = await Connected();
        byte[]? last = null;
        wire.OnSend = frame => last = frame;
        await companion.SendAsync("approve"u8.ToArray(), Soon);
        await host.ReceiveAsync(Soon);

        await wire.SendAsync(last!, Soon);

        await FluentActions.Awaiting(async () => await host.ReceiveAsync(Soon)).Should().ThrowAsync<CryptographicException>();
    }

    [Test]
    public async Task A_dropped_frame_ends_the_connection()
    {
        var (companion, host, wire) = await Connected();
        var drop = true;
        wire.OnSend = frame => { var keep = !drop; drop = false; return keep ? frame : null; };

        await companion.SendAsync("one"u8.ToArray(), Soon);
        await companion.SendAsync("two"u8.ToArray(), Soon);

        await FluentActions.Awaiting(async () => await host.ReceiveAsync(Soon)).Should().ThrowAsync<CryptographicException>();
    }

    [Test]
    public void Keys_survive_export_and_import()
    {
        var keys = DeviceKeys.Create();

        var again = DeviceKeys.Import(keys.ExportPrivate());

        again.PublicKey.Should().Equal(keys.PublicKey);
        again.Id.Should().Be(keys.Id).And.HaveLength(16);
        DeviceKeys.FingerprintOf(keys.PublicKey).Should().MatchRegex("^[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}$");
    }

    [Test]
    public void Pairing_codes_are_easy_to_read_and_type()
    {
        var code = PairingCode.Create();

        code.Should().MatchRegex("^[A-HJKMNP-Z2-9]{4}-[A-HJKMNP-Z2-9]{4}$");
        PairingCode.Normalize(" k7qm-3xtp ").Should().Be("K7QM3XTP");
    }
}

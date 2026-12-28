using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using ChaCha20Poly1305 = Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// A device's own key pair (X25519). The private half never leaves the device; the public half is what pairing
/// exchanges, and what identifies the device afterwards.
/// </summary>
public sealed class DeviceKeys
{
    private readonly X25519PrivateKeyParameters _private;

    private DeviceKeys(X25519PrivateKeyParameters key)
    {
        _private = key;
        PublicKey = key.GeneratePublicKey().GetEncoded();
    }

    /// <summary>The public key, 32 bytes.</summary>
    public byte[] PublicKey { get; }

    /// <summary>The public key as text, for storing and showing.</summary>
    public string PublicText => Convert.ToBase64String(PublicKey);

    /// <summary>A short, stable id for the key: what the relay knows a host by.</summary>
    public string Id => IdOf(PublicKey);

    /// <summary>A new random key pair.</summary>
    public static DeviceKeys Create() => new(new X25519PrivateKeyParameters(new SecureRandom()));

    /// <summary>The key pair from its private half, as <see cref="ExportPrivate"/> wrote it.</summary>
    public static DeviceKeys Import(string privateText) => new(new X25519PrivateKeyParameters(Convert.FromBase64String(privateText)));

    /// <summary>The private half, as text: keep it in the system's secure store.</summary>
    public string ExportPrivate() => Convert.ToBase64String(_private.GetEncoded());

    /// <summary>A short id for a public key: the start of its hash, in lower-case base 32.</summary>
    public static string IdOf(byte[] publicKey) => Base32(SHA256.HashData(publicKey))[..16];

    /// <summary>A few groups of characters both screens can show, to compare by eye.</summary>
    public static string FingerprintOf(byte[] publicKey)
    {
        var id = Base32(SHA256.HashData(publicKey));
        return $"{id[..4]}-{id[4..8]}-{id[8..12]}".ToUpperInvariant();
    }

    internal byte[] Agree(byte[] otherPublic)
    {
        var secret = new byte[32];
        // Throws for a public key that would give an all-zero secret (a low-order point).
        _private.GenerateSecret(new X25519PublicKeyParameters(otherPublic), secret, 0);
        return secret;
    }

    internal static string Base32(byte[] bytes)
    {
        const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return text.ToString();
    }
}

/// <summary>Why a secure connection couldn't be made.</summary>
public sealed class HandshakeException(string message) : Exception(message);

/// <summary>What the host learns from a companion's first message.</summary>
/// <param name="DevicePublicKey">The companion's public key.</param>
/// <param name="IsPairing">True when the companion is pairing with a code, not yet paired.</param>
public sealed record HandshakeHello(byte[] DevicePublicKey, bool IsPairing);

/// <summary>
/// An encrypted, authenticated connection between a host and one companion, over any frame channel.
/// </summary>
/// <remarks>
/// <para>The handshake: the companion sends a fresh key and its device key; the host answers with a fresh key of its
/// own and a sealed confirmation. Both derive the session keys from three agreements (fresh with fresh, the
/// companion's device key with the host's fresh key, the companion's fresh key with the host's key), so only the
/// paired device and the real host can read anything, and a recorded connection can't be read later even if a device
/// key leaks. While pairing, the one-time code goes into the keys too, so only someone who has the code can pair.</para>
/// <para>Every frame afterwards is sealed with ChaCha20-Poly1305 under a key for its direction and a counter, so a
/// frame that is changed, replayed, dropped or reordered ends the connection. A relay in between sees only ciphertext.</para>
/// </remarks>
public sealed class SecureChannel : IAsyncDisposable
{
    private const byte Version = 1;
    private const byte KnownDevice = 0;
    private const byte Pairing = 1;
    private const byte Refused = 0xFF;
    private const int KeySize = 32;
    private static readonly byte[] Protocol = Encoding.ASCII.GetBytes("agent-deck link v1");

    private readonly IFrameChannel _frames;
    private readonly byte[] _sendKey;
    private readonly byte[] _receiveKey;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private ulong _sent;
    private ulong _received;

    private SecureChannel(IFrameChannel frames, byte[] sendKey, byte[] receiveKey, byte[] peerPublicKey)
    {
        _frames = frames;
        _sendKey = sendKey;
        _receiveKey = receiveKey;
        PeerPublicKey = peerPublicKey;
    }

    /// <summary>The other side's device key: the host's, on a companion; the companion's, on the host.</summary>
    public byte[] PeerPublicKey { get; }

    // ── Companion side ───────────────────────────────────────────────────────────

    /// <summary>Connects a paired companion to its host, whose key it knows.</summary>
    public static Task<SecureChannel> ConnectAsync(IFrameChannel frames, DeviceKeys device, byte[] hostPublicKey, CancellationToken ct) =>
        Connect(frames, device, hostPublicKey, code: null, ct);

    /// <summary>
    /// Connects a companion that is pairing with a one-time code. The host's key is checked when the code came with
    /// it (a scanned QR code), and learned from the host when it didn't (a typed code).
    /// </summary>
    public static Task<SecureChannel> ConnectForPairingAsync(IFrameChannel frames, DeviceKeys device, byte[]? hostPublicKey, string code, CancellationToken ct) =>
        Connect(frames, device, hostPublicKey, PairingCode.Normalize(code), ct);

    private static async Task<SecureChannel> Connect(IFrameChannel frames, DeviceKeys device, byte[]? expectedHost, string? code, CancellationToken ct)
    {
        var fresh = DeviceKeys.Create();
        var mode = code is null ? KnownDevice : Pairing;
        await frames.SendAsync(Concat([Version, mode], fresh.PublicKey, device.PublicKey), ct);

        var reply = await frames.ReceiveAsync(ct) ?? throw new IOException("The host closed the connection before answering.");
        if (reply.Length == 1 && reply[0] == Refused)
        {
            throw new HandshakeException(code is null
                ? "The host doesn't know this device: it was never paired, or it was removed."
                : "The host isn't pairing right now: the code has expired or was used.");
        }

        if (reply.Length < 1 + KeySize * 2 + 16 || reply[0] != Version)
        {
            throw new HandshakeException("The host's answer isn't one this app understands.");
        }

        var hostFresh = reply[1..(1 + KeySize)];
        var hostKey = reply[(1 + KeySize)..(1 + KeySize * 2)];
        if (expectedHost is not null && !CryptographicOperations.FixedTimeEquals(hostKey, expectedHost))
        {
            throw new HandshakeException("That isn't the host this device was paired with.");
        }

        var (toHost, toCompanion) = DeriveKeys(
            mode, fresh.PublicKey, device.PublicKey, hostFresh, hostKey, code,
            fresh.Agree(hostFresh), device.Agree(hostFresh), fresh.Agree(hostKey));
        var channel = new SecureChannel(frames, toHost, toCompanion, hostKey);
        if (channel.Open(reply[(1 + KeySize * 2)..]) is not { Length: 0 })
        {
            throw new HandshakeException(code is null
                ? "The host didn't prove who it is."
                : "The pairing code is wrong or has expired.");
        }

        return channel;
    }

    // ── Host side ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Answers a companion. <paramref name="admit"/> sees who is asking and returns the one-time code to pair with
    /// (pairing), an empty string (a paired device), or null to turn it away. Returns null when it was turned away
    /// or the first message was not a handshake.
    /// </summary>
    public static async Task<SecureChannel?> AcceptAsync(IFrameChannel frames, DeviceKeys host, Func<HandshakeHello, string?> admit, CancellationToken ct)
    {
        var hello = await frames.ReceiveAsync(ct);
        if (hello is null || hello.Length != 2 + KeySize * 2 || hello[0] != Version || hello[1] is not (KnownDevice or Pairing))
        {
            return null;
        }

        var mode = hello[1];
        var companionFresh = hello[2..(2 + KeySize)];
        var companionKey = hello[(2 + KeySize)..];
        var code = admit(new HandshakeHello(companionKey, mode == Pairing));
        if (code is null || (mode == Pairing) != (code.Length > 0))
        {
            // Say so, so the companion stops trying, rather than take it for a dropped connection.
            await frames.SendAsync(new[] { Refused }, ct);
            return null;
        }

        var fresh = DeviceKeys.Create();
        byte[] dh1, dh2, dh3;
        try
        {
            dh1 = fresh.Agree(companionFresh);
            dh2 = fresh.Agree(companionKey);
            dh3 = host.Agree(companionFresh);
        }
        catch (ArgumentException)
        {
            return null; // A malformed key.
        }

        var (toHost, toCompanion) = DeriveKeys(
            mode, companionFresh, companionKey, fresh.PublicKey, host.PublicKey, mode == Pairing ? PairingCode.Normalize(code) : null,
            dh1, dh2, dh3);
        var channel = new SecureChannel(frames, toCompanion, toHost, companionKey);
        await frames.SendAsync(Concat([Version], fresh.PublicKey, host.PublicKey, channel.Seal([])), ct);
        return channel;
    }

    // ── Sending and receiving ────────────────────────────────────────────────────

    /// <summary>Seals and sends one message.</summary>
    public async ValueTask SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct);
        try
        {
            await _frames.SendAsync(Seal(message.Span), ct);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>
    /// The next message; null once the other side has closed. Throws <see cref="CryptographicException"/> for a frame
    /// that was changed, replayed or reordered.
    /// </summary>
    public async ValueTask<byte[]?> ReceiveAsync(CancellationToken ct)
    {
        var frame = await _frames.ReceiveAsync(ct);
        if (frame is null)
        {
            return null;
        }

        return Open(frame) ?? throw new CryptographicException("A message from the other side didn't check out; the connection is closed.");
    }

    public ValueTask DisposeAsync() => _frames.DisposeAsync();

    private byte[] Seal(ReadOnlySpan<byte> plain)
    {
        var cipher = new ChaCha20Poly1305();
        cipher.Init(true, new AeadParameters(new KeyParameter(_sendKey), 128, Nonce(_sent++)));
        var output = new byte[cipher.GetOutputSize(plain.Length)];
        var length = cipher.ProcessBytes(plain.ToArray(), 0, plain.Length, output, 0);
        cipher.DoFinal(output, length);
        return output;
    }

    private byte[]? Open(byte[] sealedFrame)
    {
        try
        {
            var cipher = new ChaCha20Poly1305();
            cipher.Init(false, new AeadParameters(new KeyParameter(_receiveKey), 128, Nonce(_received)));
            var output = new byte[cipher.GetOutputSize(sealedFrame.Length)];
            var length = cipher.ProcessBytes(sealedFrame, 0, sealedFrame.Length, output, 0);
            length += cipher.DoFinal(output, length);
            _received++;
            return output[..length];
        }
        catch (Exception e) when (e is Org.BouncyCastle.Crypto.InvalidCipherTextException or Org.BouncyCastle.Crypto.DataLengthException)
        {
            return null;
        }
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    private static (byte[] ToHost, byte[] ToCompanion) DeriveKeys(
        byte mode, byte[] companionFresh, byte[] companionKey, byte[] hostFresh, byte[] hostKey, string? code,
        byte[] dh1, byte[] dh2, byte[] dh3)
    {
        var transcript = SHA256.HashData(Concat(Protocol, [mode], companionFresh, companionKey, hostFresh, hostKey));
        var secret = Concat(dh1, dh2, dh3, code is null ? [] : Encoding.UTF8.GetBytes(code));
        return (Hkdf(secret, transcript, "companion to host"), Hkdf(secret, transcript, "host to companion"));
    }

    private static byte[] Hkdf(byte[] secret, byte[] salt, string info)
    {
        var hkdf = new HkdfBytesGenerator(new Sha256Digest());
        hkdf.Init(new HkdfParameters(secret, salt, Encoding.ASCII.GetBytes(info)));
        var key = new byte[KeySize];
        hkdf.GenerateBytes(key, 0, key.Length);
        return key;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var all = new byte[parts.Sum(p => p.Length)];
        var at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(all, at);
            at += part.Length;
        }

        return all;
    }
}

/// <summary>One-time pairing codes: short enough to type, and the same however they're typed.</summary>
public static class PairingCode
{
    // No 0/O, 1/I/L: easy to read off a screen.
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    /// <summary>A new random code, such as "K7QM-3XTP".</summary>
    public static string Create()
    {
        var chars = new char[8];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
    }

    /// <summary>The code without spaces, dashes or case: what goes into the keys.</summary>
    public static string Normalize(string code) =>
        new(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}

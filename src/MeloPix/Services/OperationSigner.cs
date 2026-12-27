using System.Security.Cryptography;

namespace MeloPix.Services;

/// <summary>
/// Computes the 21-byte signature file the phone checks before it imports an operation file.
/// Ported from rustunes, crates/music-protocol/src/protocol/signing.rs (MIT, Copyright (c) 2026 Feim Biba).
/// </summary>
public sealed class OperationSigner
{
    /// <summary>The fixed request this calculation belongs to. The phone's reply to it is the constructor's input.</summary>
    public static readonly byte[] HostRequest = Convert.FromHexString(
        "0101111111111111111111111111111111110440BC2785E0DBF166361E07980A" +
        "5EA48DBA95B3B8EA265D62AEFEA51BB7B190E0B77126290AD39BB13FECC08C25" +
        "A9561C517AC11E64905DA029E61BDFD0BA22C313");

    private static readonly byte[] ReplyKey = Enumerable.Repeat((byte)0x95, 16).ToArray();
    private static readonly byte[] WrapKey = Convert.FromHexString("7776EB98AB6CE602E8E892E41BA7E915");
    private static readonly byte[] KeyMask = Convert.FromHexString("C6C7C4C5CACBC8C9CECFCCCDB2B3B0B1");
    private static readonly byte[] TagMask = Convert.FromHexString("F9FAFBFCFDFEFFF0F1F2F3F4F5F6F7E8E9EAEBEC");

    private readonly byte[] _key;
    private readonly byte[] _tagMask = new byte[20];

    public OperationSigner(byte[] reply)
    {
        if (reply.Length != 83 || reply[0] != 1 || reply[1] != 1 || reply[18] != 0x40)
            throw new PhoneException(PhoneProblem.UnknownIos, "This iOS version answered with an unknown sync handshake");

        using Aes replyAes = Aes.Create();
        replyAes.Key = ReplyKey;
        byte[] decoded = replyAes.DecryptCbc(reply.AsSpan(19, 64), reply.AsSpan(2, 16), PaddingMode.None);

        byte[] seed = new byte[16];
        for (int i = 0; i < seed.Length; i++) seed[i] = (byte)(decoded[1 + i] ^ decoded[39 + i] ^ KeyMask[i]);
        using Aes wrapAes = Aes.Create();
        wrapAes.Key = WrapKey;
        _key = wrapAes.EncryptEcb(seed, PaddingMode.None);
        for (int i = 0; i < _tagMask.Length; i++) _tagMask[i] = (byte)(decoded[18 + i] ^ TagMask[i]);
    }

    public byte[] Sign(byte[] operation)
    {
        byte[] tag = HMACSHA1.HashData(_key, operation);
        byte[] signature = new byte[21];
        signature[0] = 1;
        for (int i = 0; i < tag.Length; i++) signature[i + 1] = (byte)(tag[i] ^ _tagMask[i]);
        return signature;
    }
}

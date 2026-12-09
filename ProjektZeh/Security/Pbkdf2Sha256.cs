using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace ProjektZeh.Security;

// PBKDF2-HMAC-SHA256 (RFC 8018) mit genau 32 Byte Ausgabe, also einem Block (#1033).
// Ergebnis gleich wie BouncyCastle Pkcs5S2ParametersGenerator und Rfc2898DeriveBytes.Pbkdf2 (PasswordHasherTests).
// Schnell, weil der ipad-/opad-Zustand einmal berechnet wird und jede Iteration nur zwei Kompressionen
// auf festen uint-Puffern ist: keine Allokation, keine Byte-Umwandlung und kein Objektaufruf je Iteration.
// Ohne statischen veraenderlichen Zustand (nur die Konstantentabelle), daher auf mehreren CPUs gleichzeitig nutzbar.
internal static class Pbkdf2Sha256
{
    private static readonly uint[] K =
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ];

    private const int BlockBytes = 64;
    // Laenge der Nachricht in Bit, wenn auf einen Schluesselblock genau ein Digest (32 Byte) folgt.
    private const uint InnerOuterBits = (BlockBytes + 32) * 8;

    public static byte[] Derive(byte[] password, byte[] salt, int iterations)
    {
        if (iterations < 1) throw new ArgumentException("Iterationszahl muss mindestens 1 sein.", nameof(iterations));
        var w = new uint[64];
        var ipad = new uint[8];
        var opad = new uint[8];
        var u = new uint[8];
        var t = new uint[8];
        var block = new byte[BlockBytes];
        try
        {
            // Schluessel ueber 64 Byte wird nach RFC 2104 zuerst gehasht.
            byte[] key = password.Length > BlockBytes ? Hash(password, w, block) : password;
            try
            {
                PadState(key, 0x36, ipad, w, block);
                PadState(key, 0x5c, opad, w, block);
            }
            finally { if (!ReferenceEquals(key, password)) CryptographicOperations.ZeroMemory(key); }

            // U1 = HMAC(P, S || INT(1)): innen beliebig lange Nachricht ab ipad-Zustand.
            byte[] index = [0, 0, 0, 1];
            HashFrom(ipad, BlockBytes, salt, index, u, w, block);
            Outer(opad, u, w);
            u.AsSpan().CopyTo(t);
            for (int i = 1; i < iterations; i++)
            {
                Inner(ipad, u, w);
                Outer(opad, u, w);
                t[0] ^= u[0]; t[1] ^= u[1]; t[2] ^= u[2]; t[3] ^= u[3];
                t[4] ^= u[4]; t[5] ^= u[5]; t[6] ^= u[6]; t[7] ^= u[7];
            }
            var result = new byte[32];
            for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(i * 4), t[i]);
            return result;
        }
        finally
        {
            Array.Clear(w); Array.Clear(ipad); Array.Clear(opad); Array.Clear(u); Array.Clear(t);
            CryptographicOperations.ZeroMemory(block);
        }
    }

    // Zustand nach Verarbeitung von (key xor pad) als erstem Block.
    private static void PadState(byte[] key, byte pad, uint[] state, uint[] w, byte[] block)
    {
        block.AsSpan().Fill(pad);
        for (int i = 0; i < key.Length; i++) block[i] ^= key[i];
        Init(state);
        LoadBlock(block, w);
        Compress(state, w);
    }

    // u = SHA256-Kompression ab ipad mit Nachricht u (32 Byte) und fester Auffuellung.
    private static void Inner(uint[] ipad, uint[] u, uint[] w) => CompressDigest(ipad, u, w);

    // u = SHA256-Kompression ab opad mit Nachricht u (dem inneren Digest).
    private static void Outer(uint[] opad, uint[] u, uint[] w) => CompressDigest(opad, u, w);

    private static void CompressDigest(uint[] start, uint[] u, uint[] w)
    {
        w[0] = u[0]; w[1] = u[1]; w[2] = u[2]; w[3] = u[3]; w[4] = u[4]; w[5] = u[5]; w[6] = u[6]; w[7] = u[7];
        w[8] = 0x80000000;
        w[9] = 0; w[10] = 0; w[11] = 0; w[12] = 0; w[13] = 0; w[14] = 0;
        w[15] = InnerOuterBits;
        u[0] = start[0]; u[1] = start[1]; u[2] = start[2]; u[3] = start[3];
        u[4] = start[4]; u[5] = start[5]; u[6] = start[6]; u[7] = start[7];
        Compress(u, w);
    }

    // Vollstaendiges SHA-256 ueber data (nur fuer lange Schluessel).
    private static byte[] Hash(byte[] data, uint[] w, byte[] block)
    {
        var state = new uint[8];
        Init(state);
        var digest = new uint[8];
        HashFrom(state, 0, data, ReadOnlySpan<byte>.Empty, digest, w, block);
        var result = new byte[32];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(i * 4), digest[i]);
        Array.Clear(digest);
        return result;
    }

    // digest = SHA256 ab Zustand start (nach startBytes bereits verarbeiteten Bytes) ueber first || second.
    private static void HashFrom(uint[] start, int startBytes, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second,
        uint[] digest, uint[] w, byte[] block)
    {
        start.AsSpan().CopyTo(digest);
        long total = startBytes + (long)first.Length + second.Length;
        int fill = 0;
        fill = Absorb(first, digest, w, block, fill);
        fill = Absorb(second, digest, w, block, fill);
        block[fill++] = 0x80;
        if (fill > BlockBytes - 8)
        {
            block.AsSpan(fill).Clear();
            LoadBlock(block, w);
            Compress(digest, w);
            fill = 0;
        }
        block.AsSpan(fill, BlockBytes - 8 - fill).Clear();
        BinaryPrimitives.WriteUInt64BigEndian(block.AsSpan(BlockBytes - 8), (ulong)total * 8);
        LoadBlock(block, w);
        Compress(digest, w);
    }

    private static int Absorb(ReadOnlySpan<byte> data, uint[] state, uint[] w, byte[] block, int fill)
    {
        foreach (byte value in data)
        {
            block[fill++] = value;
            if (fill < BlockBytes) continue;
            LoadBlock(block, w);
            Compress(state, w);
            fill = 0;
        }
        return fill;
    }

    private static void Init(uint[] state)
    {
        state[0] = 0x6a09e667; state[1] = 0xbb67ae85; state[2] = 0x3c6ef372; state[3] = 0xa54ff53a;
        state[4] = 0x510e527f; state[5] = 0x9b05688c; state[6] = 0x1f83d9ab; state[7] = 0x5be0cd19;
    }

    private static void LoadBlock(byte[] block, uint[] w)
    {
        for (int i = 0; i < 16; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(i * 4));
    }

    // SHA-256-Kompression; w[0..15] ist der Block, w[16..63] wird hier erweitert.
    private static void Compress(uint[] state, uint[] w)
    {
        uint[] k = K;
        for (int i = 16; i < 64; i++)
        {
            uint a = w[i - 15], b = w[i - 2];
            uint s0 = BitOperations.RotateRight(a, 7) ^ BitOperations.RotateRight(a, 18) ^ (a >> 3);
            uint s1 = BitOperations.RotateRight(b, 17) ^ BitOperations.RotateRight(b, 19) ^ (b >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint h0 = state[0], h1 = state[1], h2 = state[2], h3 = state[3];
        uint h4 = state[4], h5 = state[5], h6 = state[6], h7 = state[7];
        for (int i = 0; i < 64; i++)
        {
            uint t1 = h7 + (BitOperations.RotateRight(h4, 6) ^ BitOperations.RotateRight(h4, 11) ^ BitOperations.RotateRight(h4, 25)) +
                ((h4 & h5) ^ (~h4 & h6)) + k[i] + w[i];
            uint t2 = (BitOperations.RotateRight(h0, 2) ^ BitOperations.RotateRight(h0, 13) ^ BitOperations.RotateRight(h0, 22)) +
                ((h0 & h1) ^ (h0 & h2) ^ (h1 & h2));
            h7 = h6; h6 = h5; h5 = h4; h4 = h3 + t1;
            h3 = h2; h2 = h1; h1 = h0; h0 = t1 + t2;
        }
        state[0] += h0; state[1] += h1; state[2] += h2; state[3] += h3;
        state[4] += h4; state[5] += h5; state[6] += h6; state[7] += h7;
    }
}

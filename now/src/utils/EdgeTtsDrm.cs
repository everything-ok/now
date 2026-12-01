using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// The Sec-MS-GEC v2 token of the Edge read-aloud service.
    ///
    /// The token combines two digests - the service's own "CS64" hash
    /// and a deliberately modified SHA-256 - over the current time
    /// rounded down to a five minute boundary on the Windows epoch
    /// clock. It is a faithful port of the reference implementation
    /// (the edge-tts project's drm.py).
    ///
    /// Note that the digest looks like SHA-256 but is not: the round
    /// constant table contains three values the standard does not have,
    /// the first block starts from a precomputed state and the sigma
    /// functions are adjusted at two positions. Every masking operation
    /// sits exactly where the reference puts it; the port is pinned by
    /// reference vectors computed with the original Python code - see
    /// EdgeTtsTests.
    /// </summary>
    internal static class EdgeTtsDrm
    {
        /// <summary>Seconds between the Windows epoch (1601) and the Unix epoch (1970).</summary>
        public const long WindowsEpochOffsetSeconds = 11644473600;

        // FIPS 180-4 initial state (used to reconstruct the digest).
        private static readonly uint[] Sha256Initial =
        [
            0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
            0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
        ];

        // The precomputed working state the token digest starts from.
        private static readonly uint[] Sha256State =
        [
            0xFD9FBEA2, 0x91243CE7, 0xBE499094, 0xCD2E1E0A,
            0x6C006F49, 0x04BD35AB, 0xFEB0A7E4, 0x03EFFBD2,
        ];

        // The first fourteen schedule words of the first block.
        private static readonly uint[] Sha256Schedule =
        [
            0xEB24BF9E, 0x1558691F, 0xA0C09EE2, 0x0CFA32BA,
            0xA622EE8C, 0xD1DD9491, 0xC0DD25A0, 0xF9E70AB6,
            0xF0C31573, 0x7058CE4E, 0x7188E606, 0x00E5AB33,
            0xD258B060, 0x72766564,
        ];

        // Like the standard round constants, but three positions hold
        // values the standard does not have. Do not "fix" them.
        private static readonly uint[] Sha256RoundConstants =
        [
            0x428A2F98, 0x71374491, 0xB5C0FBCF, 0xE9B5DBA5,
            0x3956C25B, 0x59F111F1, 0x923F82A4, 0xAB1C5ED5,
            0xD807AA98, 0x12835B01, 0x243185BE, 0x550C7DC3,
            0x72BE5D74, 0x80DEB1FE, 0x9BDC06A7, 0xC19BF174,
            0xE49B69C1, 0xEFBE4786, 0x0FC19DC6, 0x240CA1CC,
            0x2DE92C6F, 0x4A7484AA, 0x5CB0A9DC, 0x76F988DA,
            0x983E5152, 0xA831C66D, 0xB00327C8, 0xBF597FC7,
            0xC6E00BF3, 0xD5A79147, 0x06CA6351, 0x14292967,
            0x27B70A85, 0x2E1B2138, 0x4D2C6DFC, 0x53380D13,
            0x650A7354, 0x766A0ABB, 0x81C2C92E, 0x92722C85,
            0xA2BFE8A1, 0xA81A664B, 0xC24B8B70, 0xC76C51A3,
            0xD192E819, 0xD6990624, 0xF40E3585, 0x106AA070,
            0x19A4C116, 0x1E376C08, 0x2748774C, 0x34B0BCB5,
            0x391C0CB3, 0x4ED8AA4A, 0x5B9CCA4F, 0x682E6FF3,
            0x748F82EE, 0x78A5636F, 0x84C87814, 0x8CC70208,
            0x90BEFFFA, 0xA4506CEB, 0xBEF9A3F7, 0xC67178F2,
        ];

        private const uint Sha256Adjustment = 0xC9DC06A7;

        // The first block runs with this table: the standard constants
        // with entry 14 replaced by the adjustment.
        private static readonly uint[] Sha256BlockConstants =
        [
            .. Sha256RoundConstants[..14],
            Sha256Adjustment,
            .. Sha256RoundConstants[15..],
        ];

        private const uint Sha256Sigma0Adjustment = 0x059C0B80;
        private const uint Sha256Sigma1Adjustment = 0x000B92C0;

        private static readonly (uint Coefficient, uint Offset)[] Cs64Coefficients =
        [
            (0xE82E91B1, 0xB32700D0), (0x44DE24C6, 0x88DFF51D),
            (0x3BEB65BC, 0x29514038), (0xC89C5933, 0xB328CBDF),
            (0x8D1EC211, 0xD405B4D5), (0x314EF5D5, 0x26E55F3C),
            (0xE92491B1, 0x607801C6), (0xF0A5B9D5, 0x82B2C1FB),
            (0x06064CF3, 0xFA51A3DA), (0xDA79FA60, 0x207CC464),
            (0xBED20560, 0x3C3C74F3), (0x89F9C9F8, 0xD2D14B61),
            (0x35FA38C6, 0xBB04A2C1), (0xCB49E3C6, 0xC5626167),
        ];

        private const uint Cs64Factor = 0x82893933;
        private const uint Cs64Adjustment0 = 0xF2F90B1A;
        private const uint Cs64Adjustment1 = 0x0B1A0000;

        /// <summary>
        /// Generates the Sec-MS-GEC v2 token for the given time.
        ///
        /// The pre-image is the time as Windows file time in 100
        /// nanosecond units, rounded down to five minutes, followed by
        /// the trusted client token. The computation deliberately runs
        /// in double precision, exactly like the reference (and the
        /// browser, whose JavaScript numbers are doubles as well): at
        /// this magnitude the float rounding is part of the algorithm,
        /// and both sides must round the same way.
        /// </summary>
        public static string GenerateSecMsGec(DateTimeOffset utcNow, string trustedClientToken)
        {
            double ticks = utcNow.ToUnixTimeSeconds();
            ticks += WindowsEpochOffsetSeconds;   // unix seconds -> Windows epoch seconds
            ticks -= ticks % 300.0;               // round down to five minutes
            ticks *= 1e9 / 100.0;                 // seconds -> 100 ns file time units

            string toHash = ticks.ToString("F0", CultureInfo.InvariantCulture) + trustedClientToken;
            byte[] data = Encoding.ASCII.GetBytes(toHash);

            byte[] digest = Sha256Digest(data);
            (uint word1, uint word2) = Cs64Digest(data, digest);

            byte[] cs64 = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(cs64, word1);
            BinaryPrimitives.WriteUInt32LittleEndian(cs64.AsSpan(4), word2);

            return HexUpper(cs64) + "-" + HexUpper(digest);
        }

        private static string HexUpper(byte[] bytes)
        {
            StringBuilder builder = new(bytes.Length * 2);
            foreach (byte b in bytes)
                builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        // ----------------------------------------------------------------
        // The modified SHA-256
        // ----------------------------------------------------------------

        private static uint Rol16(uint value) => (value << 16) | (value >> 16);

        private static uint Sigma0(uint value) =>
            (value >> 7) ^ (value << 25) ^ (value >> 18) ^ (value << 14) ^ (value >> 3);

        private static uint Sigma1(uint value) =>
            (value >> 17) ^ (value << 15) ^ (value >> 19) ^ (value << 13) ^ (value >> 10);

        /// <summary>
        /// Splits the data into little-endian 32-bit words, zero-padded
        /// to an even word count.
        /// </summary>
        private static List<uint> WordsLe4Even(byte[] data)
        {
            int paddedLength = data.Length + (4 - data.Length % 4) % 4;
            byte[] padded = new byte[paddedLength];
            data.CopyTo(padded, 0);

            var words = new List<uint>(paddedLength / 4 + 1);
            for (int i = 0; i < paddedLength; i += 4)
                words.Add(BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(i, 4)));
            if (words.Count % 2 != 0)
                words.Add(0);
            return words;
        }

        /// <summary>
        /// Expands the message schedule. When <paramref name="firstWord"/>
        /// is 31 the caller has already appended the special words.
        /// </summary>
        private static void ExpandSha256Schedule(List<uint> words, int firstWord = 16)
        {
            for (int index = firstWord; index < 64; index++)
            {
                uint x = words[index - 2];
                uint y = words[index - 15];
                words.Add(Sigma1(x) + words[index - 7] + Sigma0(y) + words[index - 16]);
            }
        }

        /// <summary>
        /// The SHA-256 rounds. The reference implementation rotates the
        /// variable roles for speed; the arithmetic is the same rounds,
        /// written in the classical register rotation (verified
        /// equivalent against the reference for both entry points).
        /// </summary>
        private static uint[] Sha256Rounds(uint[] state, List<uint> words, int firstRound, uint[] constants)
        {
            uint a = state[0], b = state[1], c = state[2], d = state[3];
            uint e = state[4], f = state[5], g = state[6], h = state[7];

            for (int i = firstRound; i < 64; i++)
            {
                uint t1 = h
                    + (Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25))
                    + (g ^ (e & (f ^ g)))
                    + constants[i]
                    + words[i];
                uint t2 = (Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22))
                    + ((a & b) | (c & (a | b)));
                h = g;
                g = f;
                f = e;
                e = d + t1;
                d = c;
                c = b;
                b = a;
                a = t1 + t2;
            }

            return [a, b, c, d, e, f, g, h];
        }

        private static uint Rotr(uint value, int bits) => (value >> bits) | (value << (32 - bits));

        /// <summary>
        /// The initial state for the token data: the first seven bytes of
        /// the pre-image are absorbed into a first block.
        /// </summary>
        private static uint[] Sha256Init(byte[] salt)
        {
            var words = new List<uint>(65);
            for (int i = 0; i < 14; i++)
                words.Add(0);

            // The salt is seven bytes: three big-endian, then four.
            words.Add((uint)((salt[0] << 16) | (salt[1] << 8) | salt[2]));
            words.Add(BinaryPrimitives.ReadUInt32BigEndian(salt.AsSpan(3, 4)));

            for (int index = 16; index < 30; index++)
            {
                ulong value = Sha256Schedule[index - 16];
                value += index == 16
                    ? Sigma1(words[index - 2]) ^ Sha256Sigma1Adjustment
                    : Sigma1(words[index - 2]);
                if (index - 7 >= 14)
                    value += words[index - 7];
                if (index == 29)
                    value += Sigma0(words[index - 15]) ^ Sha256Sigma0Adjustment;
                words.Add((uint)value);
            }

            words.Add((uint)(
                Sigma1(words[28]) + words[23] + Sigma0(words[15]) + words[14] +
                (ulong)Sha256Adjustment - Sha256RoundConstants[14]));

            ExpandSha256Schedule(words, 31);

            uint[] working = Sha256Rounds(Sha256State, words, 14, Sha256BlockConstants);
            var result = new uint[8];
            for (int i = 0; i < 8; i++)
                result[i] = Sha256Initial[i] + working[i];
            return result;
        }

        /// <summary>
        /// The token digest: the modified SHA-256 over the whole data,
        /// with the first seven bytes handled by <see cref="Sha256Init"/>.
        /// </summary>
        private static byte[] Sha256Digest(byte[] data)
        {
            long length = 57 + data.Length;
            int padZeros = (int)(((55 - length) % 64 + 64) % 64);

            int bodyLength = data.Length - 7;
            byte[] padded = new byte[bodyLength + 1 + padZeros + 8];
            Array.Copy(data, 7, padded, 0, bodyLength);
            padded[bodyLength] = 0x80;
            BinaryPrimitives.WriteUInt64BigEndian(
                padded.AsSpan(padded.Length - 8, 8), (ulong)(length * 8));

            uint[] state = Sha256Init(data[..7]);

            var words = new List<uint>(64);
            for (int offset = 0; offset < padded.Length; offset += 64)
            {
                words.Clear();
                for (int i = 0; i < 16; i++)
                    words.Add(BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(offset + i * 4, 4)));
                ExpandSha256Schedule(words);
                uint[] working = Sha256Rounds(state, words, 0, Sha256RoundConstants);
                for (int i = 0; i < 8; i++)
                    state[i] += working[i];
            }

            byte[] digest = new byte[32];
            for (int i = 0; i < 8; i++)
                BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4, 4), state[i]);
            return digest;
        }

        // ----------------------------------------------------------------
        // CS64, the service's own hash
        // ----------------------------------------------------------------

        private static (uint Word1, uint Word2) Cs64Digest(byte[] data, byte[] digest)
        {
            uint keyA = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(0, 4)) | 1;
            uint keyB = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(4, 4)) | 1;

            uint factorA = keyA * Cs64Factor;
            uint factorB = keyB * Cs64Factor;

            var terms = new List<uint>(14);
            var offsets = new List<uint>(14);
            for (int i = 0; i < Cs64Coefficients.Length; i++)
            {
                (uint coefficient, uint offset) = Cs64Coefficients[i];
                terms.Add(coefficient * (i % 2 == 0 ? factorA : factorB));
                offsets.Add(offset);
            }

            // A leading zero byte shifts the data by one byte - that is
            // what the reference hashes, and the word 0 adjustment
            // assumes it.
            byte[] prefixed = new byte[data.Length + 1];
            data.CopyTo(prefixed, 1);
            List<uint> dataWords = WordsLe4Even(prefixed);

            for (int index = 0; index < dataWords.Count; index++)
            {
                uint word = dataWords[index];
                uint term = word * (index % 2 == 0 ? keyA : keyB);
                uint offset = Rol16(word) * (index % 2 == 0 ? 0xEF0569FBu : 0xC31713DBu);
                if (index == 0)
                {
                    term += Cs64Adjustment0 * factorA;
                    offset += Cs64Adjustment1;
                }
                terms.Add(term);
                offsets.Add(offset);
            }

            ulong swapAcc = 0;
            uint swapLast = 0;
            uint state = 0;
            ulong acc = 0;

            for (int index = 0; index + 1 < terms.Count; index += 2)
            {
                uint x = terms[index];
                uint y = terms[index + 1];

                uint t = Rol16(offsets[index] + x);
                uint q = t * 0x76F50F34u;
                swapAcc += Rol16(q) * 0xC3EFEA97u + q;

                t = Rol16(offsets[index + 1] + y);
                q = t * 0x1881CE3Cu;
                swapLast = Rol16(q) * 0x35BD1EC9u + q;
                swapAcc = (swapAcc + swapLast) & 0xFFFFFFFF;

                state = state * keyA + x;
                state = Rol16(state) * 0xCF98B111u;
                state = Rol16(state) * 0x87085B9Fu;
                state = Rol16(state) * 0x12CEB96Du;
                state = Rol16(state) * 0x257E1D83u;
                acc += state;

                uint u = state * keyB + y;
                u = Rol16(u) * 0xA27416F5u;
                u = Rol16(u) * 0xD38396FFu;
                state = Rol16(Rol16(u) * 0x7C932B89u) * 0xBFA49F69u;

                acc = (acc + state) & 0xFFFFFFFF;
            }

            return (swapLast ^ state, (uint)swapAcc ^ (uint)acc);
        }
    }
}

using System;
using System.IO;
using System.Security.Cryptography;
using FusionMP.Core.Bundle;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        // Streams made by Python's lzma module (raw LZMA1 with the 5 property bytes in front), with the SHA-256 of what they unpack to.
        static readonly (string Name, int Size, string Sha, string Packed)[] LzmaCases =
        {
            ("text", 3820, "12219565E51DC95B0CBBD6273D321388907D42840D0E4D4775FC05E8C8FDA43E", "XQAAAQAAKBsIJxFG/FVNHbRqMl4uL98SwFNys4aTy1JrbcL+n1Lf8JddBCSQlDdNP1MFZoHHhsz0wQ7OtUKFVyYnwFZm1DTExz/+9XSBAr9vST35g4YwJaJIVahPw5JdVqkJkD34Ut7Wb3mYBxwRUTrbS584FN3kVG25hP5O5cuEcGKuHm9MvB5UkDsRrc1x3ZcMa+FavFbVHPAOPd4tWDc9N/Jn5e3l5xwFvX6Vys/SAza8xuXNQF9m2ct23TUCK+8jOBp9ZlUsZjsoNglSxrxAdVjgDWUA/wO7mI9pyw7Wlg7D2p4F3/iK+aY9uHX2v6rFC45MzjU+5fde8ydk4T/JIrgPRV36SmobHSphSUnvB7NyhF+BNi/pRn0dmX/JfiWuNvLsyssVdiL6RUzCq9fxaXA6EKvY24AyDH0ewi9Gww7FiAy6gQhBCVfTJJeuMtJBtUfZAaD6iAbGSDL5EP3pb2k3VJcAB9jOJy00zamAhtWPR/aekubdM9/CsDAQEubkH7xI2CIHxv/HqoAA"),
            ("zeros", 5000, "7CA5BD879F393D9DD05B14F38ADD9C0FC6B67928F7F2D261B2E47A32EE8219E3", "XQAAAQAAAG/9//+jt/9HPkgVcjlhUbiSKOajhgf57s3U1CYf//2EQAA="),
            ("rand", 3000, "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"),
            ("tiny", 1, "559AEAD08264D5795D3909718CDD05ABD49572E84FE55590EEF31A88A08FDFFD", "XQAAAQAAIMH7////4AAAAA=="),
            ("mixed", 6000, "3E59E7D76602C56C7294346A0EC62D3ACA3B8B9450798016A5B7C53BFDA29063", "XQAAAQAAAAIPVwJoxnjO2A+Q5uu2+3zmKD/X6VpBlY99Mcnr00N2jRHGFaJNxcFCsv9gli9fQZHYF7GXUeSWtd/nBmkO8dsSuVioF/FoG/K7Tbbx1nPVEKsdNm4VZVNRUwly1aSk63eQfmS67pCXIKvO3m3DBPSczjXGdUNjR27wFcJKZIR2qH6G/ndTEl93Ltg4k6P6hJUUej+r7DKcMPijbtyeV+FZOJUXU4oNUFJIMOijWt07nif3pdJ/hilvZ5hocSwa4IQaiUYcpLW6mMboxZqvhLILHLlXaX6Q1Gp9BAWHTX//mNUGOI4BZarZpQybJKjCtdoGUa1CxKacpwQCdYxsUVYu8T1FkxyiII7kaLew5xSdyEEW9fMfDGm7TU92G5aNXpLIg5QmUT8efwrqqFVj/b5U6tP9QqUYcbo5iXF0OiEOCbrSIKSLdMAH13QGlEkLKol2r9eoQM00gXp0mUdCdNYYJ//+tecL"),
            ("lc0lp2pb0", 3820, "12219565E51DC95B0CBBD6273D321388907D42840D0E4D4775FC05E8C8FDA43E", "EgAAAQAAKBvhTil37BYAPq8pnS6PhIM88aYtqzCi2F969Oi3RZueoKLnDP88XpwzSpa0ICGqBT/qAY6vB1h8razf4FJxJrB3ixEtNgBxh5q1OWb1sZB9siMPgopTaWFQEY61+Iq9dXxUid0BrvpmTNjP+N0RDi3FdF0poZzpkeMV2xl1EOQCaUOX9FYWncoV733PStfDpsm0adfi1XNxcHJhz8YGzA9pVjs9wF8lMDTAAnr5fyNGdkNHzKNvT5PeUFWxDUAD401P+iGX9MG5T8VZWslK7c5GsoNQ9HbLCy4+Du3JnANhOZri2zuAtOU2alcgoNz+EJCM1SB44LYlMrGKxCOqsaX7i4d0mqDsToLw5e7eqXr4F1rNM6Zyx/Iguahu+T5QsG1PtRWJo9e1Te+U76Mx1GwoKXnlRWZF4Yt/mRAw2jhzr5rVHdn+B6+W/eUeLvIqoJZ2/Tq4+Tqknys1kDPVrBGcspejWZd80tdlbOePJPAg1rSXajyn1f5stOWQ/+DQmAA=")
        };

        [Test]
        public static void Lzma_UnpacksWhatPythonPacked()
        {
            foreach (var (name, size, sha, packed) in LzmaCases)
            {
                byte[] got = LzmaDecoder.Decode(Convert.FromBase64String(packed), 0, size);
                Check.Equal(sha, Convert.ToHexString(SHA256.HashData(got)));
            }
        }

        [Test]
        public static void Lzma_RefusesDamagedStreams()
        {
            var (_, size, _, packed) = LzmaCases[0];
            byte[] good = Convert.FromBase64String(packed);
            bool Throws(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }
            Check.True(Throws(() => LzmaDecoder.Decode(good, 0, size + 500)), "announced size is longer than the stream");
            Check.True(Throws(() => LzmaDecoder.Decode(new byte[] { 0xFF, 0, 0, 0, 0, 0 }, 0, 10)), "bad properties");
            var cut = new byte[good.Length / 2]; Array.Copy(good, cut, cut.Length);
            Check.True(Throws(() => LzmaDecoder.Decode(cut, 0, size)), "cut short");
        }
    }
}

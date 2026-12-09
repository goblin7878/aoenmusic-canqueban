using System;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>The two weapi form fields: params (double AES, base64) and encSecKey (RSA, hex).</summary>
    public sealed class WeapiPayload
    {
        public string Params;
        public string EncSecKey;
    }

    /// <summary>
    /// NetEase weapi encryption, field-for-field against Java MuWeapi:
    /// AES-128-CBC/PKCS7 twice over the JSON, then RSA on the reversed 16-char secKey.
    /// </summary>
    public static class WeapiCrypto
    {
        private const string PresetKey = "0CoJUm6Qyw8W8jud";
        private const string Iv = "0102030405060708";
        private const string Base62 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        private const int RsaHexWidth = 256;

        private const string RsaModulusHex =
            "00e0b509f6259df8642dbc35662901477df22677ec152b5ff68ace615bb7b725152b3ab17a876aea8a5aa76d2e417629ec4ee341f56135fccf695280104e0312ecbda92557c93870114af6c9d05c4f7f0c3685b7a46bee255932575cce10b424d813cfe4875d3e82047b97ddef52741d546b8e289dc6935b3ece0462db0a22b8e7";

        private static readonly BigInteger RsaModulus = ParseMagnitudeHex(RsaModulusHex);
        private static readonly BigInteger RsaExponent = new BigInteger(65537);

        public static WeapiPayload Encrypt(string plainJson)
        {
            return Encrypt(plainJson, RandomSecretKey());
        }

        public static WeapiPayload Encrypt(string plainJson, string secretKey)
        {
            if (plainJson == null) throw new ArgumentNullException(nameof(plainJson));
            string key = string.IsNullOrEmpty(secretKey) ? RandomSecretKey() : secretKey;
            if (key.Length != 16) throw new ArgumentException("weapi secKey must be 16 characters", nameof(secretKey));
            string first = AesCbcBase64(plainJson, PresetKey);
            string second = AesCbcBase64(first, key);
            return new WeapiPayload { Params = second, EncSecKey = RsaEncrypt(key) };
        }

        /// <summary>Java: Cipher AES/CBC/PKCS5Padding with the fixed IV, base64 of the ciphertext.</summary>
        public static string AesCbcBase64(string text, string key)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (key == null || key.Length != 16) throw new ArgumentException("AES key must be 16 characters", nameof(key));
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = Encoding.UTF8.GetBytes(key);
                aes.IV = Encoding.UTF8.GetBytes(Iv);
                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    byte[] input = Encoding.UTF8.GetBytes(text);
                    byte[] output = encryptor.TransformFinalBlock(input, 0, input.Length);
                    return Convert.ToBase64String(output);
                }
            }
        }

        /// <summary>Java: new BigInteger(1, reverse(secKey) bytes).modPow(0x10001, modulus), hex padded to 256.</summary>
        public static string RsaEncrypt(string secretKey)
        {
            if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));
            var chars = secretKey.ToCharArray();
            Array.Reverse(chars);
            byte[] magnitude = Encoding.UTF8.GetBytes(new string(chars));
            BigInteger plain = FromMagnitude(magnitude);
            BigInteger cipher = BigInteger.ModPow(plain, RsaExponent, RsaModulus);
            return ToPaddedHex(cipher, RsaHexWidth);
        }

        public static string RandomSecretKey()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(16);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(Base62[bytes[i] % Base62.Length]);
            }
            return sb.ToString();
        }

        private static BigInteger FromMagnitude(byte[] bigEndian)
        {
            var littleEndian = new byte[bigEndian.Length + 1];
            for (int i = 0; i < bigEndian.Length; i++)
            {
                littleEndian[i] = bigEndian[bigEndian.Length - 1 - i];
            }
            return new BigInteger(littleEndian);
        }

        private static BigInteger ParseMagnitudeHex(string hex)
        {
            if (hex == null) throw new ArgumentNullException(nameof(hex));
            if (hex.Length % 2 != 0) hex = "0" + hex;
            var bigEndian = new byte[hex.Length / 2];
            for (int i = 0; i < bigEndian.Length; i++)
            {
                bigEndian[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            return FromMagnitude(bigEndian);
        }

        private static string ToPaddedHex(BigInteger value, int width)
        {
            byte[] littleEndian = value.ToByteArray();
            int length = littleEndian.Length;
            while (length > 0 && littleEndian[length - 1] == 0)
            {
                length--;
            }
            var sb = new StringBuilder(length * 2);
            for (int i = length - 1; i >= 0; i--)
            {
                sb.Append(littleEndian[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            string hex = sb.ToString().TrimStart('0');
            if (hex.Length == 0) hex = "0";
            if (hex.Length < width) hex = new string('0', width - hex.Length) + hex;
            return hex;
        }
    }
}

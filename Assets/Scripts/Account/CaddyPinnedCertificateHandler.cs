#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace LightSouls.Account
{
    /// <summary>
    /// Chỉ biên dịch trong Editor và Development Build để ghim đúng Caddy local root CA.
    /// Kiểm tra thời hạn + chuỗi chữ ký X509 khớp với root CA đã ghim; tuyệt đối không chấp nhận mọi chứng chỉ.
    /// Bao gồm bộ xác thực ECDSA P-256 thuần BigInteger để chạy ổn định trên Unity Mono macOS (vốn không decode được OID 1.2.840.10045.2.1).
    /// </summary>
    public sealed class CaddyPinnedCertificateHandler : CertificateHandler
    {
        private readonly string expectedRootSha256;
        private readonly List<X509Certificate2> extraStoreCerts = new List<X509Certificate2>();

        public CaddyPinnedCertificateHandler(string rootSha256, string rootPem)
        {
            expectedRootSha256 = NormalizeHex(rootSha256);
            ParsePemCertificates(rootPem, extraStoreCerts);

#if UNITY_EDITOR
            // Nếu chưa cấu hình PEM trong asset, đọc file .crt cục bộ (đã gitignore) do docker compose cp xuất ra.
            if (extraStoreCerts.Count == 0)
            {
                TryLoadEditorLocalCerts(extraStoreCerts);
            }
#endif

            if (string.IsNullOrEmpty(expectedRootSha256) && extraStoreCerts.Count > 0)
            {
                expectedRootSha256 = ComputeSha256Hex(extraStoreCerts[0].RawData);
            }
        }

        public bool HasPin => !string.IsNullOrEmpty(expectedRootSha256);

        public bool ValidateForTesting(byte[] certificateData) => ValidateCertificate(certificateData);

        protected override bool ValidateCertificate(byte[] certificateData)
        {
            if (certificateData == null || certificateData.Length == 0 || string.IsNullOrEmpty(expectedRootSha256))
            {
                Debug.LogWarning("[CaddyPin] Thiếu dữ liệu chứng chỉ hoặc chưa có SHA-256 root CA để ghim.");
                return false;
            }

            try
            {
                using var serverCert = new X509Certificate2(certificateData);
                if (!IsWithinValidityWindow(serverCert))
                {
                    Debug.LogWarning("[CaddyPin] Chứng chỉ server ngoài thời hạn hiệu lực.");
                    return false;
                }

                string serverHash = ComputeSha256Hex(serverCert.RawData);
                if (string.Equals(serverHash, expectedRootSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (extraStoreCerts.Count == 0)
                {
                    Debug.LogWarning("[CaddyPin] Chưa có root/intermediate CA trong ExtraStore (hãy xuất caddy-local-root.crt).");
                    return false;
                }

                string chainReason = "Skipped";
                try
                {
                    if (ValidateViaX509Chain(serverCert, out chainReason))
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    chainReason = ex.GetType().Name;
                }

                if (ValidateCryptographicChain(serverCert, out string cryptoReason))
                {
                    return true;
                }

                Debug.LogWarning($"[CaddyPin] Từ chối chứng chỉ: X509Chain=({chainReason}), CryptoChain=({cryptoReason}).");
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CaddyPin] Lỗi kiểm tra chứng chỉ: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private bool ValidateViaX509Chain(X509Certificate2 serverCert, out string reason)
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;

            for (int i = 0; i < extraStoreCerts.Count; i++)
            {
                chain.ChainPolicy.ExtraStore.Add(extraStoreCerts[i]);
            }

            chain.Build(serverCert);

            var statusNames = new List<string>();
            foreach (X509ChainStatus st in chain.ChainStatus)
            {
                if (st.Status != X509ChainStatusFlags.NoError &&
                    st.Status != X509ChainStatusFlags.UntrustedRoot)
                {
                    statusNames.Add(st.Status.ToString());
                }
            }

            if (statusNames.Count > 0)
            {
                reason = string.Join("|", statusNames);
                return false;
            }

            foreach (X509ChainElement element in chain.ChainElements)
            {
                string elemHash = ComputeSha256Hex(element.Certificate.RawData);
                if (string.Equals(elemHash, expectedRootSha256, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "OK";
                    return true;
                }
            }

            reason = $"RootMismatch(elements={chain.ChainElements.Count})";
            return false;
        }

        private bool ValidateCryptographicChain(X509Certificate2 leafCert, out string reason)
        {
            var current = leafCert;
            var visitedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int depth = 0; depth < 6; depth++)
            {
                string currentHash = ComputeSha256Hex(current.RawData);
                if (!visitedHashes.Add(currentHash))
                {
                    reason = $"CycleAtDepth{depth}";
                    return false;
                }

                if (string.Equals(currentHash, expectedRootSha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsWithinValidityWindow(current))
                    {
                        reason = "OK";
                        return true;
                    }
                    reason = "RootExpired";
                    return false;
                }

                X509Certificate2 issuer = FindVerifiedIssuer(current, out string findReason);
                if (issuer == null)
                {
                    reason = $"Depth{depth}:{findReason}";
                    return false;
                }

                current = issuer;
            }

            reason = "MaxDepth";
            return false;
        }

        private X509Certificate2 FindVerifiedIssuer(X509Certificate2 child, out string reason)
        {
            reason = "NoMatchingIssuer";
            for (int i = 0; i < extraStoreCerts.Count; i++)
            {
                X509Certificate2 candidate = extraStoreCerts[i];
                if (!IsWithinValidityWindow(candidate))
                {
                    continue;
                }

                if (!BytesEqual(child.IssuerName.RawData, candidate.SubjectName.RawData))
                {
                    continue;
                }

                if (VerifySignature(child, candidate, out string sigReason))
                {
                    reason = "OK";
                    return candidate;
                }
                reason = sigReason;
            }

            return null;
        }

        private static bool IsWithinValidityWindow(X509Certificate2 cert)
        {
            DateTime now = DateTime.UtcNow;
            return now >= cert.NotBefore.ToUniversalTime() && now <= cert.NotAfter.ToUniversalTime();
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static bool VerifySignature(X509Certificate2 child, X509Certificate2 issuer, out string reason)
        {
            if (!TryExtractTbsAndSignature(child.RawData, out byte[] tbsBytes, out byte[] signatureBytes))
            {
                reason = "ParseCertFailed";
                return false;
            }

            // Thử đọc trực tiếp EC P-256 public point từ RawData DER (tránh Mono X509Certificate2.PublicKey ném NotSupportedException)
            if (TryExtractUncompressedEcPoint(issuer.RawData, out byte[] qx, out byte[] qy) &&
                qx.Length == 32 && qy.Length == 32 &&
                TryParseDerEcdsaRs(signatureBytes, out BigInteger r, out BigInteger s))
            {
                bool ok = VerifyP256Sha256(tbsBytes, r, s, qx, qy);
                reason = ok ? "OK" : "P256VerifyFalse";
                return ok;
            }

            try
            {
                HashAlgorithmName hashAlg = GetHashAlgorithm(child.SignatureAlgorithm?.Value);
                using RSA rsa = issuer.GetRSAPublicKey();
                if (rsa != null)
                {
                    bool ok = rsa.VerifyData(tbsBytes, signatureBytes, hashAlg, RSASignaturePadding.Pkcs1);
                    reason = ok ? "OK" : "RsaVerifyFalse";
                    return ok;
                }
            }
            catch (Exception ex)
            {
                reason = $"RsaException:{ex.GetType().Name}";
                return false;
            }

            reason = "UnsupportedKeyOrSignature";
            return false;
        }

        private static HashAlgorithmName GetHashAlgorithm(string oid)
        {
            switch (oid)
            {
                case "1.2.840.10045.4.3.3":
                case "1.2.840.113549.1.1.12":
                    return HashAlgorithmName.SHA384;
                case "1.2.840.10045.4.3.4":
                case "1.2.840.113549.1.1.13":
                    return HashAlgorithmName.SHA512;
                default:
                    return HashAlgorithmName.SHA256;
            }
        }

        private static bool TryExtractTbsAndSignature(byte[] certDer, out byte[] tbsBytes, out byte[] signatureBytes)
        {
            tbsBytes = null;
            signatureBytes = null;

            int offset = 0;
            if (!ReadAsn1Element(certDer, ref offset, 0x30, out int seqStart, out int seqLen)) return false;
            int seqEnd = seqStart + seqLen;
            offset = seqStart;

            int tbsTlvStart = offset;
            if (!ReadAsn1Element(certDer, ref offset, 0x30, out int _, out int _)) return false;
            int tbsLen = offset - tbsTlvStart;
            tbsBytes = new byte[tbsLen];
            Buffer.BlockCopy(certDer, tbsTlvStart, tbsBytes, 0, tbsLen);

            if (!ReadAsn1Element(certDer, ref offset, 0x30, out int _, out int _)) return false;

            if (!ReadAsn1Element(certDer, ref offset, 0x03, out int bitStart, out int bitLen)) return false;
            if (bitLen < 2 || certDer[bitStart] != 0 || offset > seqEnd) return false;

            int sigLen = bitLen - 1;
            signatureBytes = new byte[sigLen];
            Buffer.BlockCopy(certDer, bitStart + 1, signatureBytes, 0, sigLen);
            return true;
        }

        private static bool TryExtractUncompressedEcPoint(byte[] certDer, out byte[] qx, out byte[] qy)
        {
            qx = null;
            qy = null;

            int offset = 0;
            if (!ReadAsn1Element(certDer, ref offset, 0x30, out int certStart, out int _)) return false;
            offset = certStart;
            if (!ReadAsn1Element(certDer, ref offset, 0x30, out int tbsStart, out int tbsLen)) return false;

            int p = tbsStart;
            int tbsEnd = tbsStart + tbsLen;

            // Optional [0] EXPLICIT version
            if (p < tbsEnd && certDer[p] == 0xA0)
            {
                if (!ReadAsn1Element(certDer, ref p, 0xA0, out int _, out int _)) return false;
            }

            // serialNumber (INTEGER), signature (SEQUENCE), issuer (SEQUENCE), validity (SEQUENCE), subject (SEQUENCE)
            if (!ReadAsn1Element(certDer, ref p, 0x02, out int _, out int _)) return false;
            if (!ReadAsn1Element(certDer, ref p, 0x30, out int _, out int _)) return false;
            if (!ReadAsn1Element(certDer, ref p, 0x30, out int _, out int _)) return false;
            if (!ReadAsn1Element(certDer, ref p, 0x30, out int _, out int _)) return false;
            if (!ReadAsn1Element(certDer, ref p, 0x30, out int _, out int _)) return false;

            // subjectPublicKeyInfo (SEQUENCE { algorithm, subjectPublicKey BIT STRING })
            if (!ReadAsn1Element(certDer, ref p, 0x30, out int spkiStart, out int spkiLen) || p > tbsEnd) return false;
            int spkiPos = spkiStart;
            if (!ReadAsn1Element(certDer, ref spkiPos, 0x30, out int _, out int _)) return false;
            if (!ReadAsn1Element(certDer, ref spkiPos, 0x03, out int keyBitStart, out int keyBitLen)) return false;
            if (spkiPos > spkiStart + spkiLen || keyBitLen < 3 || certDer[keyBitStart] != 0 || certDer[keyBitStart + 1] != 0x04)
            {
                return false;
            }

            int coordLen = (keyBitLen - 2) / 2;
            if (2 + coordLen * 2 != keyBitLen) return false;

            qx = new byte[coordLen];
            qy = new byte[coordLen];
            Buffer.BlockCopy(certDer, keyBitStart + 2, qx, 0, coordLen);
            Buffer.BlockCopy(certDer, keyBitStart + 2 + coordLen, qy, 0, coordLen);
            return true;
        }

        private static bool TryParseDerEcdsaRs(byte[] derSig, out BigInteger r, out BigInteger s)
        {
            r = BigInteger.Zero;
            s = BigInteger.Zero;
            int offset = 0;
            if (!ReadAsn1Element(derSig, ref offset, 0x30, out int seqStart, out int _)) return false;
            offset = seqStart;
            if (!ReadAsn1Element(derSig, ref offset, 0x02, out int rStart, out int rLen)) return false;
            if (!ReadAsn1Element(derSig, ref offset, 0x02, out int sStart, out int sLen)) return false;

            r = BigEndianUnsigned(derSig, rStart, rLen);
            s = BigEndianUnsigned(derSig, sStart, sLen);
            return true;
        }

        private static BigInteger BigEndianUnsigned(byte[] src, int start, int len)
        {
            byte[] buf = new byte[len + 1];
            for (int i = 0; i < len; i++)
            {
                buf[len - 1 - i] = src[start + i];
            }
            buf[len] = 0; // Byte cao nhất = 0 để BigInteger luôn dương
            return new BigInteger(buf);
        }

        // Tham số chuẩn đường cong NIST P-256 (secp256r1)
        private static readonly BigInteger P256P = ParseHexPositive("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
        private static readonly BigInteger P256A = P256P - 3;
        private static readonly BigInteger P256N = ParseHexPositive("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551");
        private static readonly BigInteger P256Gx = ParseHexPositive("6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296");
        private static readonly BigInteger P256Gy = ParseHexPositive("4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5");

        private static BigInteger ParseHexPositive(string hex)
        {
            byte[] raw = new byte[hex.Length / 2 + 1];
            for (int i = 0; i < hex.Length / 2; i++)
            {
                raw[hex.Length / 2 - 1 - i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return new BigInteger(raw);
        }

        private static bool VerifyP256Sha256(byte[] tbsBytes, BigInteger r, BigInteger s, byte[] qxBytes, byte[] qyBytes)
        {
            if (r <= 0 || r >= P256N || s <= 0 || s >= P256N)
            {
                return false;
            }

            byte[] digest;
            using (var sha = SHA256.Create())
            {
                digest = sha.ComputeHash(tbsBytes);
            }

            BigInteger e = BigEndianUnsigned(digest, 0, digest.Length);
            BigInteger qx = BigEndianUnsigned(qxBytes, 0, qxBytes.Length);
            BigInteger qy = BigEndianUnsigned(qyBytes, 0, qyBytes.Length);

            BigInteger w = BigInteger.ModPow(s, P256N - 2, P256N);
            BigInteger u1 = (e * w) % P256N;
            BigInteger u2 = (r * w) % P256N;

            (BigInteger gx, BigInteger gy, bool gInf) = EcMultiply(P256Gx, P256Gy, u1);
            (BigInteger px, BigInteger py, bool pInf) = EcMultiply(qx, qy, u2);
            (BigInteger rx, BigInteger _, bool rInf) = EcAdd(gx, gy, gInf, px, py, pInf);

            if (rInf)
            {
                return false;
            }

            return (rx % P256N) == r;
        }

        private static BigInteger ModP(BigInteger v)
        {
            BigInteger res = v % P256P;
            return res.Sign < 0 ? res + P256P : res;
        }

        private static (BigInteger x, BigInteger y, bool inf) EcAdd(
            BigInteger x1, BigInteger y1, bool inf1,
            BigInteger x2, BigInteger y2, bool inf2)
        {
            if (inf1) return (x2, y2, inf2);
            if (inf2) return (x1, y1, false);

            if (x1 == x2)
            {
                if (ModP(y1 + y2) == 0)
                {
                    return (0, 0, true);
                }

                BigInteger num = ModP(3 * x1 * x1 + P256A);
                BigInteger denInv = BigInteger.ModPow(ModP(2 * y1), P256P - 2, P256P);
                BigInteger lam = ModP(num * denInv);
                BigInteger x3 = ModP(lam * lam - 2 * x1);
                BigInteger y3 = ModP(lam * (x1 - x3) - y1);
                return (x3, y3, false);
            }
            else
            {
                BigInteger num = ModP(y2 - y1);
                BigInteger denInv = BigInteger.ModPow(ModP(x2 - x1), P256P - 2, P256P);
                BigInteger lam = ModP(num * denInv);
                BigInteger x3 = ModP(lam * lam - x1 - x2);
                BigInteger y3 = ModP(lam * (x1 - x3) - y1);
                return (x3, y3, false);
            }
        }

        private static (BigInteger x, BigInteger y, bool inf) EcMultiply(BigInteger gx, BigInteger gy, BigInteger k)
        {
            BigInteger rx = 0, ry = 0;
            bool rInf = true;
            BigInteger qx = gx, qy = gy;
            bool qInf = false;

            while (k > 0)
            {
                if (!k.IsEven)
                {
                    (rx, ry, rInf) = EcAdd(rx, ry, rInf, qx, qy, qInf);
                }
                (qx, qy, qInf) = EcAdd(qx, qy, qInf, qx, qy, qInf);
                k >>= 1;
            }

            return (rx, ry, rInf);
        }

        private static bool ReadAsn1Element(byte[] data, ref int offset, byte expectedTag, out int contentStart, out int contentLen)
        {
            contentStart = 0;
            contentLen = 0;
            if (data == null || offset >= data.Length || data[offset] != expectedTag)
            {
                return false;
            }

            offset++;
            if (offset >= data.Length) return false;

            int lenByte = data[offset++];
            if ((lenByte & 0x80) == 0)
            {
                contentLen = lenByte;
            }
            else
            {
                int numOctets = lenByte & 0x7F;
                if (numOctets == 0 || numOctets > 4 || offset + numOctets > data.Length) return false;
                contentLen = 0;
                for (int i = 0; i < numOctets; i++)
                {
                    contentLen = (contentLen << 8) | data[offset++];
                }
            }

            if (contentLen < 0 || offset + contentLen > data.Length) return false;
            contentStart = offset;
            offset += contentLen;
            return true;
        }

        private static void TryLoadEditorLocalCerts(List<X509Certificate2> target)
        {
            string rootCertPath = Path.GetFullPath("Tools/PlayerProfileApi/caddy-local-root.crt");
            if (File.Exists(rootCertPath))
            {
                ParsePemCertificates(File.ReadAllText(rootCertPath), target);
            }

            string intermediatePath = Path.GetFullPath("Tools/PlayerProfileApi/caddy-local-intermediate.crt");
            if (File.Exists(intermediatePath))
            {
                ParsePemCertificates(File.ReadAllText(intermediatePath), target);
            }
        }

        private static string NormalizeHex(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return value.Replace(":", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
        }

        private static string ComputeSha256Hex(byte[] rawData)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(rawData);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("X2"));
            }
            return sb.ToString();
        }

        private static void ParsePemCertificates(string pem, List<X509Certificate2> target)
        {
            if (string.IsNullOrWhiteSpace(pem))
            {
                return;
            }

            const string header = "-----BEGIN CERTIFICATE-----";
            const string footer = "-----END CERTIFICATE-----";
            int searchStart = 0;

            while (searchStart < pem.Length)
            {
                int start = pem.IndexOf(header, searchStart, StringComparison.Ordinal);
                if (start < 0) break;

                int end = pem.IndexOf(footer, start + header.Length, StringComparison.Ordinal);
                if (end < 0) break;

                string base64 = pem.Substring(start + header.Length, end - (start + header.Length))
                    .Replace("\r", string.Empty)
                    .Replace("\n", string.Empty)
                    .Trim();

                try
                {
                    byte[] der = Convert.FromBase64String(base64);
                    target.Add(new X509Certificate2(der));
                }
                catch
                {
                    // Bỏ qua block PEM lỗi định dạng
                }

                searchStart = end + footer.Length;
            }
        }
    }
}
#endif

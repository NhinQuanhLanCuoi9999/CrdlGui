using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CrdlGui.Services;
using Xunit;

namespace CrdlGui.Tests;

public sealed class WvdInspectorTests
{
    [Fact]
    public void InspectWvdBytes_ValidV2L3WithPkcs1DerKey_ExtractsAllMetadata()
    {
        using var rsa = RSA.Create(2048);
        var keyBytes = rsa.ExportRSAPrivateKey();
        var created = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var expires = DateTimeOffset.UtcNow.AddYears(2);
        var clientId = BuildClientIdentificationBlob(
            systemId: 4464,
            serialHex: "AABBCCDDEEFF0011",
            createdUnix: created.ToUnixTimeSeconds(),
            expiresUnix: expires.ToUnixTimeSeconds(),
            algorithm: 1,
            company: "Generic",
            model: "Android CDM",
            build: "build-123",
            vmpBytes: new byte[] { 1, 2, 3, 4, 5 });

        var wvd = BuildWvd(version: 2, deviceType: 2, securityLevel: 3, keyBytes, clientId);
        var result = WvdInspector.InspectWvdBytes(wvd, @"C:\devices\android_l3.wvd");

        Assert.True(result.Ok);
        Assert.True(result.IsWvdContainer);
        Assert.Equal(2, result.WvdVersion);
        Assert.Equal("ANDROID", result.DeviceType);
        Assert.Equal("L3", result.SecurityLevel);
        Assert.True(result.IsL3);
        Assert.False(result.IsL1);
        Assert.Equal(2048, result.RsaKeyBits);
        Assert.Equal((uint)4464, result.SystemId);
        Assert.Equal("aabbccddeeff0011", result.CertSerial);
        Assert.Equal("2024-06-01", result.CertCreated);
        Assert.Equal("RSA", result.CertAlgorithm);
        Assert.Equal("Generic", result.Company);
        Assert.Equal("Android CDM", result.Model);
        Assert.Equal("build-123", result.Build);
        Assert.Equal(5, result.VmpBytes);
        Assert.Equal(64, result.Sha256?.Length);
        Assert.Null(result.Warning);
        Assert.Contains("sysid 4464", result.FormatDeviceSummary());

        var events = result.ToCheckEvents();
        Assert.Equal(2, events.Count);
        Assert.Equal("device", events[0].Check);
        Assert.True(events[0].Ok);
        Assert.Equal("true", events[0].Get("struct_ok"));
        Assert.Equal("device_load", events[1].Check);
        Assert.Equal("4464", events[1].Get("system_id"));
    }

    [Fact]
    public void InspectWvdBytes_ValidV2L1ChromeWithPkcs8Key_DetectsL1AndMismatchWarning()
    {
        using var rsa = RSA.Create(2048);
        var keyBytes = rsa.ExportPkcs8PrivateKey();
        var clientId = BuildClientIdentificationBlob(
            systemId: 7777,
            serialHex: "01020304",
            createdUnix: 1700000000,
            expiresUnix: null,
            algorithm: 1,
            company: "Google",
            model: "ChromeCDM",
            build: null,
            vmpBytes: null);

        var wvd = BuildWvd(version: 2, deviceType: 1, securityLevel: 1, keyBytes, clientId);
        var result = WvdInspector.InspectWvdBytes(wvd, @"C:\devices\chrome_l3_mislabeled.wvd");

        Assert.True(result.Ok);
        Assert.Equal("CHROME", result.DeviceType);
        Assert.Equal("L1", result.SecurityLevel);
        Assert.True(result.IsL1);
        Assert.False(result.IsL3);
        Assert.NotNull(result.Warning);
        Assert.Contains("filename says l3 but header declares L1", result.Warning);
    }

    [Fact]
    public void InspectWvdBytes_ValidV1WithTrailingVmp_ParsesAndEmitsV1Warning()
    {
        using var rsa = RSA.Create(2048);
        var keyBytes = rsa.ExportRSAPrivateKey();
        var clientId = BuildClientIdentificationBlob(
            systemId: 9001,
            serialHex: "1122",
            createdUnix: 1700000000,
            expiresUnix: null,
            algorithm: 1,
            company: "LegacyCo",
            model: "V1Box",
            build: null,
            vmpBytes: null);

        var v1Vmp = new byte[] { 10, 20, 30, 40, 50, 60, 70 };
        var wvdV1 = BuildWvd(version: 1, deviceType: 2, securityLevel: 3, keyBytes, clientId, v1Vmp: v1Vmp);

        var result = WvdInspector.InspectWvdBytes(wvdV1, @"C:\devices\legacy_l3.wvd");

        Assert.True(result.Ok);
        Assert.Equal(1, result.WvdVersion);
        Assert.Equal(7, result.VmpBytes);
        Assert.Equal((uint)9001, result.SystemId);
        Assert.NotNull(result.Warning);
        Assert.Contains("WVD v1 container", result.Warning);
    }

    [Fact]
    public void InspectFile_ClientIdAndPrivateKeyPemPair_WorksFromEitherPath()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportRSAPrivateKeyPem();
        var clientId = BuildClientIdentificationBlob(
            systemId: 5555,
            serialHex: "CAFE",
            createdUnix: 1710000000,
            expiresUnix: null,
            algorithm: 1,
            company: "PairVendor",
            model: "PairModel",
            build: null,
            vmpBytes: null);

        var dir = Directory.CreateTempSubdirectory("wvd-pair-");
        try
        {
            var clientIdPath = Path.Combine(dir.FullName, "client_id.bin");
            var privKeyPath = Path.Combine(dir.FullName, "private_key.pem");
            File.WriteAllBytes(clientIdPath, clientId);
            File.WriteAllText(privKeyPath, pem);

            var fromClientId = WvdInspector.InspectFile(clientIdPath);
            var fromPrivKey = WvdInspector.InspectFile(privKeyPath);

            foreach (var r in new[] { fromClientId, fromPrivKey })
            {
                Assert.True(r.Ok);
                Assert.False(r.IsWvdContainer);
                Assert.Equal("KEYPAIR", r.DeviceType);
                Assert.Equal((uint)5555, r.SystemId);
                Assert.Equal("PairVendor", r.Company);
                Assert.Equal(2048, r.RsaKeyBits);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void InspectFile_MissingSiblingFileInPair_FailsWithClearError()
    {
        var dir = Directory.CreateTempSubdirectory("wvd-missing-sib-");
        try
        {
            var clientIdPath = Path.Combine(dir.FullName, "client_id.bin");
            File.WriteAllBytes(clientIdPath, new byte[] { 1, 2, 3 });

            var result = WvdInspector.InspectFile(clientIdPath);

            Assert.False(result.Ok);
            Assert.Contains("private_key.pem", result.Error);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void InspectWvdBytes_ExpiredCert_AddsExpirationWarning()
    {
        using var rsa = RSA.Create(2048);
        var keyBytes = rsa.ExportRSAPrivateKey();
        var clientId = BuildClientIdentificationBlob(
            systemId: 1234,
            serialHex: "01",
            createdUnix: 1500000000,
            expiresUnix: 1600000000, // 2020-09-13 (in the past)
            algorithm: 1,
            company: null,
            model: null,
            build: null,
            vmpBytes: null);

        var wvd = BuildWvd(version: 2, deviceType: 2, securityLevel: 3, keyBytes, clientId);
        var result = WvdInspector.InspectWvdBytes(wvd);

        Assert.True(result.Ok);
        Assert.NotNull(result.Warning);
        Assert.Contains("expired", result.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InspectWvdBytes_CorruptedAndTruncatedBlobs_FailGracefully()
    {
        Assert.False(WvdInspector.InspectWvdBytes(null).Ok);
        Assert.False(WvdInspector.InspectWvdBytes(Array.Empty<byte>()).Ok);
        Assert.False(WvdInspector.InspectWvdBytes(Encoding.ASCII.GetBytes("NOTWVD123456789")).Ok);
        Assert.False(WvdInspector.InspectWvdBytes(new byte[] { (byte)'W', (byte)'V', (byte)'D', 2, 2, 3 }).Ok);

        // Unsupported version 3
        var badVersion = new byte[] { (byte)'W', (byte)'V', (byte)'D', 3, 2, 3, 0, 0, 0, 0, 0 };
        var v3 = WvdInspector.InspectWvdBytes(badVersion);
        Assert.False(v3.Ok);
        Assert.Contains("unsupported WVD version", v3.Error);

        // Truncated private key length (claims 500 bytes, only 4 provided)
        var truncKey = new byte[] { (byte)'W', (byte)'V', (byte)'D', 2, 2, 3, 0, 0x01, 0xF4, 1, 2, 3, 4 };
        Assert.False(WvdInspector.InspectWvdBytes(truncKey).Ok);

        // Valid header + valid key + invalid protobuf client_id
        using var rsa = RSA.Create(2048);
        var keyBytes = rsa.ExportRSAPrivateKey();
        var badProtoWvd = BuildWvd(2, 2, 3, keyBytes, new byte[] { 0xFF, 0xFF, 0xFF });
        var badProtoRes = WvdInspector.InspectWvdBytes(badProtoWvd);
        Assert.False(badProtoRes.Ok);
        Assert.Equal(2048, badProtoRes.RsaKeyBits);

        // Trailing bytes on WVD v2
        var validClientId = BuildClientIdentificationBlob(1, "01", 1700000000, null, 1, null, null, null, null);
        var validV2 = BuildWvd(2, 2, 3, keyBytes, validClientId);
        var withTrailing = validV2.Concat(new byte[] { 0x00, 0x01 }).ToArray();
        var trailingRes = WvdInspector.InspectWvdBytes(withTrailing);
        Assert.False(trailingRes.Ok);
        Assert.Contains("trailing", trailingRes.Error, StringComparison.OrdinalIgnoreCase);

        // Valid client_id + invalid RSA key bytes
        var badKeyWvd = BuildWvd(2, 2, 3, new byte[] { 1, 2, 3, 4 }, validClientId);
        var badKeyRes = WvdInspector.InspectWvdBytes(badKeyWvd);
        Assert.False(badKeyRes.Ok);

        // Non-RSA EC PEM rejected
        using var ecdsa = ECDsa.Create();
        var ecPem = Encoding.ASCII.GetBytes(ecdsa.ExportECPrivateKeyPem());
        var ecRes = WvdInspector.InspectRawPair(validClientId, ecPem);
        Assert.False(ecRes.Ok);
    }

    private static byte[] BuildWvd(
        byte version,
        byte deviceType,
        byte securityLevel,
        byte[] privateKey,
        byte[] clientId,
        byte[]? v1Vmp = null)
    {
        using var ms = new MemoryStream();
        ms.Write("WVD"u8);
        ms.WriteByte(version);
        ms.WriteByte(deviceType);
        ms.WriteByte(securityLevel);
        ms.WriteByte(0); // flags

        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)privateKey.Length);
        ms.Write(lenBuf);
        ms.Write(privateKey);

        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)clientId.Length);
        ms.Write(lenBuf);
        ms.Write(clientId);

        if (version == 1)
        {
            var vmp = v1Vmp ?? Array.Empty<byte>();
            BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)vmp.Length);
            ms.Write(lenBuf);
            ms.Write(vmp);
        }

        return ms.ToArray();
    }

    private static byte[] BuildClientIdentificationBlob(
        uint systemId,
        string serialHex,
        long createdUnix,
        long? expiresUnix,
        int algorithm,
        string? company,
        string? model,
        string? build,
        byte[]? vmpBytes)
    {
        using var certMs = new MemoryStream();
        WriteLengthDelimited(certMs, 2, Convert.FromHexString(serialHex));
        WriteVarintField(certMs, 3, (ulong)createdUnix);
        WriteVarintField(certMs, 5, systemId);
        WriteVarintField(certMs, 9, (ulong)algorithm);
        if (expiresUnix is { } exp)
            WriteVarintField(certMs, 12, (ulong)exp);

        using var signedCertMs = new MemoryStream();
        WriteLengthDelimited(signedCertMs, 1, certMs.ToArray());

        using var clientIdMs = new MemoryStream();
        WriteVarintField(clientIdMs, 1, 1); // DRM_DEVICE_CERTIFICATE
        WriteLengthDelimited(clientIdMs, 2, signedCertMs.ToArray());

        void AddClientInfo(string name, string? val)
        {
            if (val is null) return;
            using var nv = new MemoryStream();
            WriteLengthDelimited(nv, 1, Encoding.UTF8.GetBytes(name));
            WriteLengthDelimited(nv, 2, Encoding.UTF8.GetBytes(val));
            WriteLengthDelimited(clientIdMs, 3, nv.ToArray());
        }

        AddClientInfo("company_name", company);
        AddClientInfo("model_name", model);
        AddClientInfo("build_info", build);

        if (vmpBytes is { Length: > 0 })
            WriteLengthDelimited(clientIdMs, 7, vmpBytes);

        return clientIdMs.ToArray();
    }

    private static void WriteVarintField(Stream s, int fieldNumber, ulong value)
    {
        WriteVarint(s, (ulong)((fieldNumber << 3) | 0));
        WriteVarint(s, value);
    }

    private static void WriteLengthDelimited(Stream s, int fieldNumber, byte[] data)
    {
        WriteVarint(s, (ulong)((fieldNumber << 3) | 2));
        WriteVarint(s, (ulong)data.Length);
        s.Write(data, 0, data.Length);
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        while (value >= 0x80)
        {
            s.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        s.WriteByte((byte)value);
    }
}

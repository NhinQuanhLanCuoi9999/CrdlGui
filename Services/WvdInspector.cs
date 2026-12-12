using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CrdlGui.Models;

namespace CrdlGui.Services;

/// <summary>Result of offline inspection of a Widevine device (.wvd or client_id.bin/private_key.pem).</summary>
public sealed record WvdInspectionResult
{
    private static readonly IReadOnlyDictionary<string, string> EmptyClientInfo =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public bool Ok { get; init; }
    public string FilePath { get; init; } = "";
    public long SizeBytes { get; init; }
    public string? Sha256 { get; init; }
    public bool IsWvdContainer { get; init; }
    public int? WvdVersion { get; init; }
    public byte? DeviceTypeCode { get; init; }
    public byte? SecurityLevelCode { get; init; }
    public string? DeviceType { get; init; }
    public string? SecurityLevel { get; init; }
    public int PrivateKeyBytes { get; init; }
    public int ClientIdBytes { get; init; }
    public int VmpBytes { get; init; }
    public int RsaKeyBits { get; init; }
    public uint? SystemId { get; init; }
    public string? CertSerial { get; init; }
    public DateTimeOffset? CertCreatedDate { get; init; }
    public string? CertCreated { get; init; }
    public int? CertAgeDays { get; init; }
    public DateTimeOffset? CertExpiresDate { get; init; }
    public string? CertExpires { get; init; }
    public string? CertAlgorithm { get; init; }
    public string? Company { get; init; }
    public string? Model { get; init; }
    public string? Build { get; init; }
    public string? Warning { get; init; }
    public string? Error { get; init; }
    public string? Detail { get; init; }
    public IReadOnlyDictionary<string, string> ClientInfo { get; init; } = EmptyClientInfo;

    public bool IsL1 => string.Equals(SecurityLevel, "L1", StringComparison.OrdinalIgnoreCase);
    public bool IsL3 => string.Equals(SecurityLevel, "L3", StringComparison.OrdinalIgnoreCase);

    /// <summary>Formats a concise UI detail string matching MainViewModel's device detail line.</summary>
    public string FormatDeviceSummary()
    {
        var parts = new List<string>(4);
        if (SystemId is { } sid) parts.Add($"sysid {sid}");
        if (!string.IsNullOrEmpty(CertCreated)) parts.Add($"cert {CertCreated}");
        if (!string.IsNullOrEmpty(Company)) parts.Add(Company);
        if (!string.IsNullOrEmpty(Model)) parts.Add(Model);
        if (parts.Count == 0 && !string.IsNullOrEmpty(Detail)) parts.Add(Detail);
        return string.Join(" · ", parts);
    }

    /// <summary>Produces a single unified <see cref="CheckEvent"/> with all parsed metadata.</summary>
    public CheckEvent ToCheckEvent()
    {
        var fields = BuildAllFields();
        return new CheckEvent
        {
            Check = "device",
            Ok = Ok,
            Detail = Detail,
            Error = Error,
            Fields = fields
        };
    }

    /// <summary>
    /// Produces the <c>device</c> and <c>device_load</c> <see cref="CheckEvent"/> sequence
    /// matching <c>crdl.exe --check --json-progress</c>.
    /// </summary>
    public IReadOnlyList<CheckEvent> ToCheckEvents()
    {
        var deviceFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(FilePath)) deviceFields["file"] = FilePath;
        if (SizeBytes > 0) deviceFields["size_bytes"] = SizeBytes.ToString();
        if (!string.IsNullOrEmpty(Sha256)) deviceFields["sha256"] = Sha256;
        if (WvdVersion is { } ver) deviceFields["wvd_version"] = ver.ToString();
        if (!string.IsNullOrEmpty(DeviceType)) deviceFields["device_type"] = DeviceType;
        if (!string.IsNullOrEmpty(SecurityLevel)) deviceFields["security_level"] = SecurityLevel;
        if (PrivateKeyBytes > 0) deviceFields["private_key_b"] = PrivateKeyBytes.ToString();
        if (ClientIdBytes > 0) deviceFields["client_id_b"] = ClientIdBytes.ToString();
        if (IsWvdContainer) deviceFields["struct_ok"] = (WvdVersion is 1 or 2 && ClientIdBytes > 0).ToString().ToLowerInvariant();
        if (!string.IsNullOrEmpty(Warning)) deviceFields["warning"] = Warning;

        var deviceEvent = new CheckEvent
        {
            Check = "device",
            Ok = Ok,
            Detail = IsWvdContainer && Ok
                ? $"{DeviceType ?? "?"}, {SecurityLevel ?? "?"}, {SizeBytes} bytes"
                : Detail,
            Error = Error,
            Fields = deviceFields
        };

        if (!Ok)
            return new[] { deviceEvent };

        var loadFields = BuildLoadFields();
        var loadDetail = SystemId is { } sid ? $"system_id {sid}" : "loaded";
        var loadEvent = new CheckEvent
        {
            Check = "device_load",
            Ok = true,
            Detail = loadDetail,
            Fields = loadFields
        };

        return new[] { deviceEvent, loadEvent };
    }

    private Dictionary<string, string> BuildAllFields()
    {
        var fields = BuildLoadFields();
        if (!string.IsNullOrEmpty(FilePath)) fields["file"] = FilePath;
        if (SizeBytes > 0) fields["size_bytes"] = SizeBytes.ToString();
        if (!string.IsNullOrEmpty(Sha256)) fields["sha256"] = Sha256;
        if (WvdVersion is { } ver) fields["wvd_version"] = ver.ToString();
        if (!string.IsNullOrEmpty(DeviceType)) fields["device_type"] = DeviceType;
        if (!string.IsNullOrEmpty(SecurityLevel)) fields["security_level"] = SecurityLevel;
        if (PrivateKeyBytes > 0) fields["private_key_b"] = PrivateKeyBytes.ToString();
        if (ClientIdBytes > 0) fields["client_id_b"] = ClientIdBytes.ToString();
        if (RsaKeyBits > 0) fields["rsa_key_bits"] = RsaKeyBits.ToString();
        if (!string.IsNullOrEmpty(Warning)) fields["warning"] = Warning;
        return fields;
    }

    private Dictionary<string, string> BuildLoadFields()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (SystemId is { } sid) fields["system_id"] = sid.ToString();
        if (!string.IsNullOrEmpty(CertSerial)) fields["cert_serial"] = CertSerial;
        if (!string.IsNullOrEmpty(CertCreated)) fields["cert_created"] = CertCreated;
        if (CertAgeDays is { } age) fields["cert_age_days"] = age.ToString();
        if (!string.IsNullOrEmpty(CertExpires)) fields["cert_expires"] = CertExpires;
        if (!string.IsNullOrEmpty(CertAlgorithm)) fields["cert_algorithm"] = CertAlgorithm;
        if (!string.IsNullOrEmpty(Company)) fields["company"] = Company;
        if (!string.IsNullOrEmpty(Model)) fields["model"] = Model;
        if (!string.IsNullOrEmpty(Build)) fields["build"] = Build;
        fields["vmp"] = VmpBytes > 0 ? $"{VmpBytes} bytes" : "absent";
        return fields;
    }
}

/// <summary>
/// Pure C# offline Widevine device inspector supporting WVD v1/v2 containers and
/// <c>client_id.bin</c>/<c>private_key.pem</c> key pairs without external dependencies.
/// </summary>
public static class WvdInspector
{
    public static WvdInspectionResult InspectFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new WvdInspectionResult
            {
                Ok = false,
                Error = "no device path given",
                Detail = "pass path to .wvd or client_id.bin"
            };
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = path,
                Error = ex.Message,
                Detail = "check the device file path"
            };
        }

        if (Directory.Exists(fullPath))
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = fullPath,
                Error = $"{fullPath} is a directory",
                Detail = "point at the device file itself"
            };
        }

        if (!File.Exists(fullPath))
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = fullPath,
                Error = $"file not found: {fullPath}",
                Detail = "check the device file path"
            };
        }

        var fileName = Path.GetFileName(fullPath);
        if (string.Equals(Path.GetExtension(fileName), ".wvd", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var raw = File.ReadAllBytes(fullPath);
                return InspectWvdBytes(raw, fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new WvdInspectionResult
                {
                    Ok = false,
                    FilePath = fullPath,
                    IsWvdContainer = true,
                    Error = ex.Message
                };
            }
        }

        if (string.Equals(fileName, "client_id.bin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "private_key.pem", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(fullPath) ?? "";
            var clientIdPath = Path.Combine(dir, "client_id.bin");
            var privateKeyPath = Path.Combine(dir, "private_key.pem");

            try
            {
                if (!File.Exists(clientIdPath))
                {
                    return new WvdInspectionResult
                    {
                        Ok = false,
                        FilePath = fullPath,
                        Error = $"missing sibling file: {clientIdPath}"
                    };
                }
                if (!File.Exists(privateKeyPath))
                {
                    return new WvdInspectionResult
                    {
                        Ok = false,
                        FilePath = fullPath,
                        Error = $"missing sibling file: {privateKeyPath}"
                    };
                }

                var clientIdBytes = File.ReadAllBytes(clientIdPath);
                var privateKeyBytes = File.ReadAllBytes(privateKeyPath);
                return InspectRawPair(clientIdBytes, privateKeyBytes, fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new WvdInspectionResult
                {
                    Ok = false,
                    FilePath = fullPath,
                    Error = ex.Message
                };
            }
        }

        return new WvdInspectionResult
        {
            Ok = false,
            FilePath = fullPath,
            Error = $"{fileName} is not a .wvd file, client_id.bin, or private_key.pem"
        };
    }

    /// <summary>Parses and validates an in-memory WVD v1 or v2 container blob.</summary>
    public static WvdInspectionResult InspectWvdBytes(byte[]? raw, string? filePath = null)
    {
        if (raw is null || raw.Length == 0)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                IsWvdContainer = true,
                Error = "WVD file is empty"
            };
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(raw));

        // Minimum WVD layout: "WVD"(3) + version(1) + type(1) + seclevel(1) + flags(1)
        // + private_key_len(2) + client_id_len(2) = 11 bytes.
        if (raw.Length < 11 || raw[0] != (byte)'W' || raw[1] != (byte)'V' || raw[2] != (byte)'D')
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                SizeBytes = raw.Length,
                Sha256 = sha256,
                IsWvdContainer = true,
                Error = "container layout is invalid (missing WVD signature or truncated header)"
            };
        }

        var version = raw[3];
        var typeCode = raw[4];
        var secLevelCode = raw[5];
        _ = raw[6]; // flags byte

        var deviceType = DeviceTypeLabel(typeCode);
        var securityLevel = DeviceSecurityLabel(secLevelCode);

        if (version is not (1 or 2))
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                SizeBytes = raw.Length,
                Sha256 = sha256,
                IsWvdContainer = true,
                WvdVersion = version,
                DeviceTypeCode = typeCode,
                SecurityLevelCode = secLevelCode,
                DeviceType = deviceType,
                SecurityLevel = securityLevel,
                Error = $"unsupported WVD version {version} (expected 1 or 2)"
            };
        }

        var offset = 7;
        var privateKeyLen = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(offset, 2));
        offset += 2;
        if (offset + privateKeyLen + 2 > raw.Length)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                SizeBytes = raw.Length,
                Sha256 = sha256,
                IsWvdContainer = true,
                WvdVersion = version,
                DeviceTypeCode = typeCode,
                SecurityLevelCode = secLevelCode,
                DeviceType = deviceType,
                SecurityLevel = securityLevel,
                PrivateKeyBytes = privateKeyLen,
                Error = "container layout is invalid (truncated private key)"
            };
        }

        var privateKeyBytes = raw.AsSpan(offset, privateKeyLen);
        offset += privateKeyLen;

        var clientIdLen = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(offset, 2));
        offset += 2;
        if (offset + clientIdLen > raw.Length)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                SizeBytes = raw.Length,
                Sha256 = sha256,
                IsWvdContainer = true,
                WvdVersion = version,
                DeviceTypeCode = typeCode,
                SecurityLevelCode = secLevelCode,
                DeviceType = deviceType,
                SecurityLevel = securityLevel,
                PrivateKeyBytes = privateKeyLen,
                ClientIdBytes = clientIdLen,
                Error = "container layout is invalid (truncated client_id)"
            };
        }

        var clientIdBytes = raw.AsSpan(offset, clientIdLen);
        offset += clientIdLen;

        ReadOnlySpan<byte> v1VmpBytes = default;
        if (version == 1)
        {
            if (offset + 2 > raw.Length)
            {
                return new WvdInspectionResult
                {
                    Ok = false,
                    FilePath = filePath ?? "",
                    SizeBytes = raw.Length,
                    Sha256 = sha256,
                    IsWvdContainer = true,
                    WvdVersion = version,
                    DeviceTypeCode = typeCode,
                    SecurityLevelCode = secLevelCode,
                    DeviceType = deviceType,
                    SecurityLevel = securityLevel,
                    PrivateKeyBytes = privateKeyLen,
                    ClientIdBytes = clientIdLen,
                    Error = "container layout is invalid (missing WVD v1 vmp length)"
                };
            }

            var vmpLen = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(offset, 2));
            offset += 2;
            if (offset + vmpLen != raw.Length)
            {
                return new WvdInspectionResult
                {
                    Ok = false,
                    FilePath = filePath ?? "",
                    SizeBytes = raw.Length,
                    Sha256 = sha256,
                    IsWvdContainer = true,
                    WvdVersion = version,
                    DeviceTypeCode = typeCode,
                    SecurityLevelCode = secLevelCode,
                    DeviceType = deviceType,
                    SecurityLevel = securityLevel,
                    PrivateKeyBytes = privateKeyLen,
                    ClientIdBytes = clientIdLen,
                    VmpBytes = vmpLen,
                    Error = "container layout is invalid (WVD v1 vmp size mismatch or trailing bytes)"
                };
            }

            v1VmpBytes = raw.AsSpan(offset, vmpLen);
        }
        else if (offset != raw.Length)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                SizeBytes = raw.Length,
                Sha256 = sha256,
                IsWvdContainer = true,
                WvdVersion = version,
                DeviceTypeCode = typeCode,
                SecurityLevelCode = secLevelCode,
                DeviceType = deviceType,
                SecurityLevel = securityLevel,
                PrivateKeyBytes = privateKeyLen,
                ClientIdBytes = clientIdLen,
                Error = "container layout is invalid (unexpected trailing bytes in WVD v2)"
            };
        }

        return ParsePayload(
            clientIdBytes,
            privateKeyBytes,
            v1VmpBytes,
            filePath ?? "",
            raw.Length,
            sha256,
            isWvdContainer: true,
            wvdVersion: version,
            deviceTypeCode: typeCode,
            securityLevelCode: secLevelCode,
            deviceType: deviceType,
            securityLevel: securityLevel);
    }

    /// <summary>Parses and validates a raw <c>client_id.bin</c> and <c>private_key.pem</c> pair.</summary>
    public static WvdInspectionResult InspectRawPair(
        byte[]? clientIdBytes,
        byte[]? privateKeyBytes,
        string? filePath = null)
    {
        if (clientIdBytes is null || clientIdBytes.Length == 0)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                Error = "client_id.bin is empty"
            };
        }

        if (privateKeyBytes is null || privateKeyBytes.Length == 0)
        {
            return new WvdInspectionResult
            {
                Ok = false,
                FilePath = filePath ?? "",
                ClientIdBytes = clientIdBytes.Length,
                Error = "private_key.pem is empty"
            };
        }

        return ParsePayload(
            clientIdBytes,
            privateKeyBytes,
            default,
            filePath ?? "",
            clientIdBytes.Length + privateKeyBytes.Length,
            sha256: null,
            isWvdContainer: false,
            wvdVersion: null,
            deviceTypeCode: null,
            securityLevelCode: null,
            deviceType: "KEYPAIR",
            securityLevel: null);
    }

    private static WvdInspectionResult ParsePayload(
        ReadOnlySpan<byte> clientIdBytes,
        ReadOnlySpan<byte> privateKeyBytes,
        ReadOnlySpan<byte> v1VmpBytes,
        string filePath,
        long totalSize,
        string? sha256,
        bool isWvdContainer,
        int? wvdVersion,
        byte? deviceTypeCode,
        byte? securityLevelCode,
        string? deviceType,
        string? securityLevel)
    {
        var baseResult = new WvdInspectionResult
        {
            FilePath = filePath,
            SizeBytes = totalSize,
            Sha256 = sha256,
            IsWvdContainer = isWvdContainer,
            WvdVersion = wvdVersion,
            DeviceTypeCode = deviceTypeCode,
            SecurityLevelCode = securityLevelCode,
            DeviceType = deviceType,
            SecurityLevel = securityLevel,
            PrivateKeyBytes = privateKeyBytes.Length,
            ClientIdBytes = clientIdBytes.Length
        };

        if (!TryValidateRsaPrivateKey(privateKeyBytes, out var keyBits, out var keyError))
            return baseResult with { Ok = false, Error = keyError };

        if (!TryDecodeClientIdentification(clientIdBytes, out var parsed, out var protoError))
            return baseResult with { Ok = false, RsaKeyBits = keyBits, Error = protoError };

        var vmpLen = parsed.VmpDataLength > 0 ? parsed.VmpDataLength : v1VmpBytes.Length;
        var warnings = BuildWarnings(filePath, wvdVersion, securityLevelCode, parsed.CertExpiresDate);

        var detailParts = new List<string>(4);
        if (parsed.SystemId is { } sid) detailParts.Add($"sysid {sid}");
        if (!string.IsNullOrEmpty(parsed.CertCreated)) detailParts.Add($"cert {parsed.CertCreated}");
        if (!string.IsNullOrEmpty(parsed.Company)) detailParts.Add(parsed.Company);
        if (!string.IsNullOrEmpty(parsed.Model)) detailParts.Add(parsed.Model);
        if (detailParts.Count == 0 && !string.IsNullOrEmpty(deviceType) && !string.IsNullOrEmpty(securityLevel))
            detailParts.Add($"{deviceType}, {securityLevel}");

        return baseResult with
        {
            Ok = true,
            RsaKeyBits = keyBits,
            VmpBytes = vmpLen,
            SystemId = parsed.SystemId,
            CertSerial = parsed.CertSerial,
            CertCreatedDate = parsed.CertCreatedDate,
            CertCreated = parsed.CertCreated,
            CertAgeDays = parsed.CertAgeDays,
            CertExpiresDate = parsed.CertExpiresDate,
            CertExpires = parsed.CertExpires,
            CertAlgorithm = parsed.CertAlgorithm,
            Company = parsed.Company,
            Model = parsed.Model,
            Build = parsed.Build,
            ClientInfo = parsed.ClientInfo,
            Warning = warnings,
            Detail = string.Join(" · ", detailParts)
        };
    }

    private static string? BuildWarnings(
        string filePath,
        int? wvdVersion,
        byte? securityLevelCode,
        DateTimeOffset? expiresDate)
    {
        var list = new List<string>(2);

        if (!string.IsNullOrEmpty(filePath) && securityLevelCode is { } sl)
        {
            var lowerName = Path.GetFileName(filePath).ToLowerInvariant();
            if (lowerName.Contains("l3", StringComparison.Ordinal) && sl == 1)
                list.Add("filename says l3 but header declares L1");
            else if (lowerName.Contains("l1", StringComparison.Ordinal) && sl == 3)
                list.Add("filename says l1 but header declares L3");
        }

        if (wvdVersion == 1)
            list.Add("WVD v1 container (crdl.exe requires WVD v2)");

        if (expiresDate is { } exp && exp < DateTimeOffset.UtcNow)
            list.Add($"DRM certificate expired on {exp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

        return list.Count == 0 ? null : string.Join("; ", list);
    }

    private static bool TryValidateRsaPrivateKey(
        ReadOnlySpan<byte> keyBytes,
        out int keyBits,
        out string error)
    {
        keyBits = 0;
        error = "";

        if (keyBytes.IsEmpty)
        {
            error = "private key is empty";
            return false;
        }

        using var rsa = RSA.Create();

        // Check for PEM first (private_key.pem, or PEM stored inside .wvd).
        var trimmed = TrimLeadingAsciiWhitespace(keyBytes);
        if (trimmed.StartsWith("-----"u8))
        {
            var pemText = Encoding.ASCII.GetString(trimmed);
            if (!PemEncoding.TryFind(pemText, out var pemFields))
            {
                error = "invalid PEM private key header";
                return false;
            }

            var label = pemText.AsSpan(pemFields.Label).ToString();
            if (label is not ("RSA PRIVATE KEY" or "PRIVATE KEY"))
            {
                error = $"unsupported PEM private key label: {label}";
                return false;
            }

            try
            {
                rsa.ImportFromPem(pemText);
                keyBits = rsa.KeySize;
                return keyBits > 0;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                error = $"parse private key: {ex.Message}";
                return false;
            }
        }

        // Raw DER bytes: try PKCS#1 first, then PKCS#8.
        try
        {
            rsa.ImportRSAPrivateKey(keyBytes, out var read);
            if (read == keyBytes.Length && rsa.KeySize > 0)
            {
                keyBits = rsa.KeySize;
                return true;
            }
        }
        catch (CryptographicException)
        {
        }

        try
        {
            rsa.ImportPkcs8PrivateKey(keyBytes, out var read);
            if (read == keyBytes.Length && rsa.KeySize > 0)
            {
                keyBits = rsa.KeySize;
                return true;
            }
        }
        catch (CryptographicException)
        {
        }

        error = "parse private key: unsupported or corrupt RSA key format";
        return false;
    }

    private static ReadOnlySpan<byte> TrimLeadingAsciiWhitespace(ReadOnlySpan<byte> data)
    {
        var i = 0;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        return data[i..];
    }

    private sealed class ParsedClientId
    {
        public uint? SystemId { get; set; }
        public string? CertSerial { get; set; }
        public DateTimeOffset? CertCreatedDate { get; set; }
        public string? CertCreated { get; set; }
        public int? CertAgeDays { get; set; }
        public DateTimeOffset? CertExpiresDate { get; set; }
        public string? CertExpires { get; set; }
        public string? CertAlgorithm { get; set; }
        public string? Company { get; set; }
        public string? Model { get; set; }
        public string? Build { get; set; }
        public int VmpDataLength { get; set; }
        public Dictionary<string, string> ClientInfo { get; } = new(StringComparer.Ordinal);
    }

    private static bool TryDecodeClientIdentification(
        ReadOnlySpan<byte> clientIdBytes,
        out ParsedClientId parsed,
        out string error)
    {
        parsed = new ParsedClientId();
        error = "";

        if (clientIdBytes.IsEmpty)
        {
            error = "unmarshal client id: empty client_id blob";
            return false;
        }

        try
        {
            ReadOnlySpan<byte> tokenBytes = default;
            var reader = new ProtoReader(clientIdBytes);
            while (reader.TryReadTag(out var fieldNumber, out var wireType))
            {
                switch (fieldNumber, wireType)
                {
                    case (2, ProtoWireType.LengthDelimited):
                        tokenBytes = reader.ReadBytes();
                        break;
                    case (3, ProtoWireType.LengthDelimited):
                        var nvBytes = reader.ReadBytes();
                        if (TryReadNameValue(nvBytes, out var name, out var value) && !string.IsNullOrEmpty(name))
                        {
                            parsed.ClientInfo[name] = value;
                            switch (name)
                            {
                                case "company_name":
                                    parsed.Company = value;
                                    break;
                                case "model_name":
                                    parsed.Model = value;
                                    break;
                                case "build_info":
                                    parsed.Build = value;
                                    break;
                            }
                        }
                        break;
                    case (7, ProtoWireType.LengthDelimited):
                        var vmpBytes = reader.ReadBytes();
                        parsed.VmpDataLength = vmpBytes.Length;
                        break;
                    default:
                        reader.SkipField(wireType, fieldNumber);
                        break;
                }
            }

            if (tokenBytes.IsEmpty)
            {
                error = "unmarshal client id: missing DRM certificate token";
                return false;
            }

            if (!TryExtractDrmCertificate(tokenBytes, out var drmCertBytes, out error))
                return false;

            if (!TryParseDrmCertificate(drmCertBytes, parsed, out error))
                return false;

            return true;
        }
        catch (FormatException ex)
        {
            error = $"unmarshal client id: {ex.Message}";
            return false;
        }
    }

    private static bool TryReadNameValue(ReadOnlySpan<byte> data, out string name, out string value)
    {
        name = "";
        value = "";
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var fieldNumber, out var wireType))
        {
            switch (fieldNumber, wireType)
            {
                case (1, ProtoWireType.LengthDelimited):
                    name = Encoding.UTF8.GetString(reader.ReadBytes());
                    break;
                case (2, ProtoWireType.LengthDelimited):
                    value = Encoding.UTF8.GetString(reader.ReadBytes());
                    break;
                default:
                    reader.SkipField(wireType, fieldNumber);
                    break;
            }
        }
        return true;
    }

    private static bool TryExtractDrmCertificate(
        ReadOnlySpan<byte> signedCertBytes,
        out ReadOnlySpan<byte> drmCertBytes,
        out string error)
    {
        drmCertBytes = default;
        error = "";

        try
        {
            var reader = new ProtoReader(signedCertBytes);
            while (reader.TryReadTag(out var fieldNumber, out var wireType))
            {
                if (fieldNumber == 1 && wireType == ProtoWireType.LengthDelimited)
                    drmCertBytes = reader.ReadBytes();
                else
                    reader.SkipField(wireType, fieldNumber);
            }

            if (drmCertBytes.IsEmpty)
            {
                error = "unmarshal signed cert: missing drm_certificate payload";
                return false;
            }
            return true;
        }
        catch (FormatException ex)
        {
            error = $"unmarshal signed cert: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseDrmCertificate(
        ReadOnlySpan<byte> certBytes,
        ParsedClientId parsed,
        out string error)
    {
        error = "";
        try
        {
            ulong? algorithmCode = null;
            var reader = new ProtoReader(certBytes);
            while (reader.TryReadTag(out var fieldNumber, out var wireType))
            {
                switch (fieldNumber, wireType)
                {
                    case (2, ProtoWireType.LengthDelimited):
                        var serial = reader.ReadBytes();
                        parsed.CertSerial = Convert.ToHexStringLower(serial);
                        break;
                    case (3, ProtoWireType.Varint):
                        var createdSec = reader.ReadVarint();
                        if (createdSec > 0 && createdSec <= uint.MaxValue)
                        {
                            var created = DateTimeOffset.FromUnixTimeSeconds((long)createdSec);
                            parsed.CertCreatedDate = created;
                            parsed.CertCreated = created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                            parsed.CertAgeDays = (int)((DateTimeOffset.UtcNow - created).TotalHours / 24.0);
                        }
                        break;
                    case (5, ProtoWireType.Varint):
                        var sysId = reader.ReadVarint();
                        if (sysId <= uint.MaxValue)
                            parsed.SystemId = (uint)sysId;
                        break;
                    case (9, ProtoWireType.Varint):
                        algorithmCode = reader.ReadVarint();
                        break;
                    case (12, ProtoWireType.Varint):
                        var expiresSec = reader.ReadVarint();
                        if (expiresSec > 0 && expiresSec <= uint.MaxValue)
                        {
                            var expires = DateTimeOffset.FromUnixTimeSeconds((long)expiresSec);
                            parsed.CertExpiresDate = expires;
                            parsed.CertExpires = expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        }
                        break;
                    default:
                        reader.SkipField(wireType, fieldNumber);
                        break;
                }
            }

            // Proto2 default for DrmCertificate.algorithm is RSA (1).
            parsed.CertAlgorithm = (algorithmCode ?? 1) switch
            {
                0 => "UNKNOWN_ALGORITHM",
                1 => "RSA",
                2 => "ECC_SECP256R1",
                3 => "ECC_SECP384R1",
                4 => "ECC_SECP521R1",
                var other => $"ALG_{other}"
            };

            return true;
        }
        catch (FormatException ex)
        {
            error = $"unmarshal cert: {ex.Message}";
            return false;
        }
    }

    private static string DeviceSecurityLabel(byte level) => level switch
    {
        1 => "L1",
        2 => "L2",
        3 => "L3",
        _ => $"L{level}"
    };

    private static string DeviceTypeLabel(byte type) => type switch
    {
        1 => "CHROME",
        2 => "ANDROID",
        _ => $"type{type}"
    };

    private enum ProtoWireType
    {
        Varint = 0,
        Fixed64 = 1,
        LengthDelimited = 2,
        StartGroup = 3,
        EndGroup = 4,
        Fixed32 = 5
    }

    private ref struct ProtoReader
    {
        private readonly ReadOnlySpan<byte> _buffer;
        private int _offset;

        public ProtoReader(ReadOnlySpan<byte> buffer)
        {
            _buffer = buffer;
            _offset = 0;
        }

        public bool TryReadTag(out int fieldNumber, out ProtoWireType wireType)
        {
            if (_offset >= _buffer.Length)
            {
                fieldNumber = 0;
                wireType = 0;
                return false;
            }

            var tag = ReadVarint();
            var rawWire = (int)(tag & 0x07);
            var rawField = tag >> 3;
            if (rawField == 0 || rawField > int.MaxValue || rawWire > 5)
                throw new FormatException("invalid protobuf tag");

            fieldNumber = (int)rawField;
            wireType = (ProtoWireType)rawWire;
            if (wireType == ProtoWireType.EndGroup)
                throw new FormatException("unexpected protobuf end-group tag");

            return true;
        }

        public ulong ReadVarint()
        {
            ulong result = 0;
            var shift = 0;
            for (var i = 0; i < 10; i++)
            {
                if (_offset >= _buffer.Length)
                    throw new FormatException("truncated protobuf varint");

                var b = _buffer[_offset++];
                if (i == 9 && b > 1)
                    throw new FormatException("overflow in protobuf varint");

                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return result;
                shift += 7;
            }

            throw new FormatException("overlong protobuf varint");
        }

        public ReadOnlySpan<byte> ReadBytes()
        {
            var len = ReadVarint();
            if (len > int.MaxValue || _offset + (int)len > _buffer.Length)
                throw new FormatException("truncated protobuf length-delimited field");

            var slice = _buffer.Slice(_offset, (int)len);
            _offset += (int)len;
            return slice;
        }

        public void SkipField(ProtoWireType wireType, int startFieldNumber, int depth = 0)
        {
            if (depth > 32)
                throw new FormatException("protobuf group nesting limit exceeded");

            switch (wireType)
            {
                case ProtoWireType.Varint:
                    _ = ReadVarint();
                    break;
                case ProtoWireType.Fixed64:
                    if (_offset + 8 > _buffer.Length)
                        throw new FormatException("truncated protobuf fixed64");
                    _offset += 8;
                    break;
                case ProtoWireType.LengthDelimited:
                    _ = ReadBytes();
                    break;
                case ProtoWireType.Fixed32:
                    if (_offset + 4 > _buffer.Length)
                        throw new FormatException("truncated protobuf fixed32");
                    _offset += 4;
                    break;
                case ProtoWireType.StartGroup:
                    while (true)
                    {
                        if (_offset >= _buffer.Length)
                            throw new FormatException("unterminated protobuf group");

                        var tag = ReadVarint();
                        var innerWire = (ProtoWireType)(tag & 0x07);
                        var innerField = tag >> 3;
                        if (innerField == 0 || innerField > int.MaxValue || (int)innerWire > 5)
                            throw new FormatException("invalid protobuf tag inside group");

                        if (innerWire == ProtoWireType.EndGroup)
                        {
                            if ((int)innerField != startFieldNumber)
                                throw new FormatException("mismatched protobuf end-group tag");
                            break;
                        }

                        SkipField(innerWire, (int)innerField, depth + 1);
                    }
                    break;
                default:
                    throw new FormatException($"unsupported protobuf wire type {(int)wireType}");
            }
        }
    }
}

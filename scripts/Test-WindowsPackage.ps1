[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [string]$ArchivePath,
    [string]$ExpectedVersion = ''
)

$ErrorActionPreference = 'Stop'
$packageName = 'Locara-windows-x64.zip'
# Keep these byte limits aligned with AppSelfUpdater.
$maxArchiveBytes = 250MB
$maxExpandedBytes = 512MB
$expectedEntries = @('Locara.Desktop.exe', 'LICENSE', 'THIRD-PARTY-LICENSES.txt', 'Windows-Release.md')
$regexOptions = [Text.RegularExpressions.RegexOptions]'Compiled, CultureInvariant'
$pathOptions = $regexOptions -bor [Text.RegularExpressions.RegexOptions]::IgnoreCase
$bytesToText = [Text.Encoding]::GetEncoding(28591)

# Hashes of the exact lowercased ASCII CodeView paths shipped by the locked
# dependencies. A match also requires a CodeView signature and null terminator.
$dependencyPdbDigests = @(
    '307c762fc5e411e77ec5bec958f878daee5e929aa0c1d898255973df446e1c16' # singlefilehost.pdb
    'd78bcf3519e00d26f9cbf9eedce44cad0821b4df76f52aa1ee57d7bb0af832aa' # mscordaccore.pdb
    '2ee7a2f52e9b9cc22563bfdac25b201f0e0c391a78294aa1bdf4b04476647334' # DirectWriteForwarder.pdb
    'b7aed5d7b34008b5589261abab27a46302c50f2c9f1961c5393cbede3c125561' # System.Printing.pdb
    '5e64e2abc7a1e46bcdc2992936f5cac8afd1215d6abc355454af9fb53f522965' # PenImc_cor3.pdb
    '65d4a78fd78bf264af1fe43dd6f8fb63e1e01d57eeef28101014ec5417291043' # PresentationNative_cor3.pdb
    '55fbc8621e1cf2bd5e07c1f7a895bec38e593cfd09cc7be649348a3305c2c79c' # vcruntime140.amd64.pdb
    'd94d29180b5ab1ee2a22da52e6a53dc902745ca795a8889cbadfbf9e5e4981a8' # wpfgfx_cor3.pdb
    '6ff8fffc0c48a9377c06fc69b050e5b5d3e9e9960dfd763e30ccf7f668c0a4f9' # ClosedXML.pdb
    '2d6a49942fc8a44cca80325afb25bf2de68f357eafe4b5a45aedc9cfa54fd60e' # DocumentFormat.OpenXml.pdb
    '5545ea3a160da64fbb38d76ce62b898291d39527fabf088a42200d09db662bb9' # DocumentFormat.OpenXml.Framework.pdb
    'd78e2c1bdf6b640eab73c76a4b5be824b3fc3b8ff43157b6d456291e85614317' # ExcelNumberFormat.pdb
    'c1e469a2e5ab99ed3915c786201a844783d37c8a4997e638fc1b4ee750786fb6' # SQLitePCLRaw.batteries_v2.pdb
    '94b4fe645e42fc3e3ac08e15a273901e7abd3ae12a0e7145ce85025c30a4bad2' # SQLitePCLRaw.core.pdb
    'ee7184bd6fa041ae21d289b86055bbdc90c6f476a193cc6d63abb29403b3ca99' # SQLitePCLRaw.provider.e_sqlite3.pdb
    'ff69f5f0bfe53aa8332d635ad493ffb51134c8a6074292da8a8e9242a2bb8778' # ZstdSharp.pdb
    '12e64e97e934a848f68d2ce9b3cde30e6bcf235ffa92485153e28f325772f954' # e_sqlite3.pdb
)
# Exact lowercased "<bundle-entry>:<sha256-of-decompressed-MPDB>" digests for locked
# third-party dependencies that ship embedded Portable PDBs at top level (depth 0).
$dependencyEmbeddedPdbDigests = @(
    'rbush.dll:af3ee46589280599a32dea1eb9f9baf5aa80af1667756db50c9af9e48c2bcf19' # RBush 4.0.0
)
$nativeBuildRoot = '[A-Z]:\\a\\_work\\1\\s\\src\\'
$runtimeSource = 'runtime\\src\\coreclr\\(?:vm|jit|dlls\\mscoree|debug\\daccess)\\'
$wpfSource = 'Microsoft\.DotNet\.Wpf\\src\\PresentationNative\\(?:DWriteWrapper|ums\\(?:msls\\ls4\\src|pts3\\src|shared\\(?:inci|src)))\\'
$wpfGraphicsSource = 'wpf\\src\\Microsoft\.DotNet\.Wpf\\src\\WpfGfx\\(?:common\\shared|core\\(?:hw|resources|sw\\swlib|uce|meta)|shared\\util\\UtilLib)\\'
$knownNativeSource = [regex]::new(
    '\G' + $nativeBuildRoot + '(?:' + $runtimeSource + '|' + $wpfSource + '|' + $wpfGraphicsSource + ')[A-Z0-9_.-]+\.(?:cpp|c|h|inl)(?=\x00)',
    $pathOptions
)

function Test-DependencyPdb([string]$Text, [int]$Start) {
    if ($Start -lt 24 -or $Text.Substring($Start - 24, 4) -cne 'RSDS') { return $false }
    $end = $Text.IndexOf([char]0, $Start, [Math]::Min(300, $Text.Length - $Start))
    if ($end -lt 0) { return $false }
    $pdbPath = $Text.Substring($Start, $end - $Start)
    if (!$pdbPath.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)) { return $false }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = $sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($pdbPath.ToLowerInvariant())) }
    finally { $sha.Dispose() }
    return $dependencyPdbDigests -contains [BitConverter]::ToString($digest).Replace('-', '').ToLowerInvariant()
}
$credential = [regex]::new(
    '(?<![A-Za-z0-9_])(?:sk-[A-Za-z0-9_-]{16,}|AIza[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{16,}|' +
    'github_pat_[A-Za-z0-9_]{16,}|nfp_[A-Za-z0-9]{16,}|0x[A-Fa-f0-9]{64}(?![A-Fa-f0-9]))',
    $regexOptions
)

# A drive letter alone is common in executable bytes. Require a path component and
# separator, or a longer component with a text terminator for a root-level name.
$nameChar = '[A-Z0-9_.#+()-]'
$nameBody = '[A-Z0-9_.#+() -]'
$drivePath = '(?<![A-Z0-9_])[A-Z]:[\\/](?![\\/])(?:' +
    $nameChar + $nameBody + '{0,254}[\\/]' + $nameChar + '{2}|' +
    $nameChar + $nameBody + '{2,254}(?=[\x00\r\n"'']|\z))'
$uncPath = '\\\\(?:\?\\UNC\\)?[A-Z0-9_.-]{2,}\\[A-Z0-9_.-]{2,}'
$posixPath = '(?<![A-Z0-9_.:/\\-])(?:file://)?/(?:home|Users|mnt/[A-Z]|root|Volumes|workspace|workspaces|projects|builds|tmp)/[^/\s\x00]'
$machinePath = [regex]::new($drivePath + '|' + $uncPath + '|' + $posixPath, $pathOptions)

# Test the text encodings with fixed-width byte indexing so both UTF-16 alignments
# and strings across read boundaries are covered. Include UTF-8 bytes for local names.
$privatePaths = @(
    (Split-Path -Parent $PSScriptRoot)
    [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    $env:USERPROFILE
    $env:HOME
    $env:GITHUB_WORKSPACE
    $env:RUNNER_WORKSPACE
)
$privateNames = @($env:USERNAME, [Environment]::UserName)
$privatePatterns = @()
$contextBytes = 2048
foreach ($privatePath in $privatePaths) {
    if ([string]::IsNullOrWhiteSpace($privatePath) -or $privatePath.TrimEnd('\', '/').Length -lt 4) { continue }
    $contextBytes = [Math]::Max($contextBytes, 2 * ([Text.Encoding]::UTF8.GetByteCount($privatePath) + 32))
    foreach ($separator in @('\', '/')) {
        $pathText = $privatePath.Replace('\', $separator).Replace('/', $separator)
        $privatePatterns += [regex]::Escape($pathText)
        $privatePatterns += [regex]::Escape($bytesToText.GetString([Text.Encoding]::UTF8.GetBytes($pathText)))
    }
}
foreach ($privateName in $privateNames) {
    # Short account names are checked in paths, where they can be distinguished from program text.
    if ([string]::IsNullOrWhiteSpace($privateName) -or $privateName.Length -lt 4) { continue }
    $contextBytes = [Math]::Max($contextBytes, 2 * ([Text.Encoding]::UTF8.GetByteCount($privateName) + 32))
    foreach ($nameText in @($privateName, $bytesToText.GetString([Text.Encoding]::UTF8.GetBytes($privateName)))) {
        $privatePatterns += '(?<![\p{L}\p{N}_.-])' + [regex]::Escape($nameText) + '(?![\p{L}\p{N}_.-])'
    }
}
$localIdentity = [regex]::new(($privatePatterns | Select-Object -Unique) -join '|', $pathOptions)

function Find-PackageTextIssue([string]$Text, [int]$Start, [int]$End, [bool]$Executable, [bool]$SingleByte) {
    $hit = $credential.Match($Text, $Start)
    if ($hit.Success -and $hit.Index -lt $End) { return 'credential pattern' }

    $hit = $localIdentity.Match($Text, $Start)
    if ($hit.Success -and $hit.Index -lt $End) { return 'local identity or workspace path' }

    for ($hit = $machinePath.Match($Text, $Start); $hit.Success -and $hit.Index -lt $End; $hit = $hit.NextMatch()) {
        if ($Executable -and $knownNativeSource.IsMatch($Text, $hit.Index)) { continue }
        if ($Executable -and $SingleByte -and (Test-DependencyPdb $Text $hit.Index)) { continue }
        return 'absolute machine path'
    }
}

if (-not ('LocaraPackageBinaryInspector' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public static class LocaraPackageBinaryInspector
{
    private const int MaxRecursionDepth = 4;
    private const int MaxBundleEntries = 4096;
    private const int MaxPortablePdbBytes = 64 * 1024 * 1024;
    private const uint BsjbMagic = 0x424A5342;

    // Official .NET single-file bundle placeholder signature (preceded by Int64 headerOffset).
    private static readonly byte[] BundleSignature = new byte[] {
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38,
        0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18,
        0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae
    };

    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    private sealed class ScanContext
    {
        public Regex Credential;
        public Regex LocalIdentity;
        public Regex MachinePath;
        public Regex KnownNativeSource;
        public HashSet<string> DependencyPdbDigests;
        public HashSet<string> DependencyEmbeddedPdbDigests;
        public long MaxExpandedBytes;
        public bool PlayerBundle;
    }

    private struct ManifestResourceEntry
    {
        public string Name;
        public uint Offset;
    }

    public static string InspectExecutable(
        Stream stream,
        Regex credential,
        Regex localIdentity,
        Regex machinePath,
        Regex knownNativeSource,
        string[] dependencyPdbDigests,
        string[] dependencyEmbeddedPdbDigests,
        long maxExpandedBytes)
    {
        if (stream == null || !stream.CanSeek) throw new InvalidDataException("Executable stream is not seekable.");
        ScanContext ctx = new ScanContext();
        ctx.Credential = credential;
        ctx.LocalIdentity = localIdentity;
        ctx.MachinePath = machinePath;
        ctx.KnownNativeSource = knownNativeSource;
        ctx.DependencyPdbDigests = new HashSet<string>(dependencyPdbDigests ?? new string[0], StringComparer.OrdinalIgnoreCase);
        ctx.DependencyEmbeddedPdbDigests = new HashSet<string>(dependencyEmbeddedPdbDigests ?? new string[0], StringComparer.OrdinalIgnoreCase);
        ctx.MaxExpandedBytes = maxExpandedBytes;

        return InspectApp(stream, ctx);
    }

    private static string InspectApp(Stream stream, ScanContext ctx)
    {
        long fileLength = stream.Length;
        long bundleHeaderOffset = FindBundleHeaderOffset(stream, fileLength);
        if (ctx.PlayerBundle && bundleHeaderOffset <= 0)
            throw new InvalidDataException("Player setup is not a single-file bundle.");

        // 1. Inspect outer PE image itself (singlefilehost or standalone/synthetic PE).
        long outerLen = fileLength;
        if (bundleHeaderOffset > 0)
        {
            long peEnd = TryGetPeImageEnd(stream, fileLength);
            if (peEnd > 0 && peEnd < outerLen) outerLen = peEnd;
        }
        if (outerLen > 0 && outerLen <= ctx.MaxExpandedBytes)
        {
            byte[] outerBytes = ReadExactAt(stream, 0, (int)outerLen);
            if (IsPeImage(outerBytes))
            {
                string outerIssue = InspectPe("Locara.Desktop.exe", outerBytes, 0, ctx);
                if (outerIssue != null) return outerIssue;
            }
        }

        // 2. Inspect .NET single-file bundle entries if present.
        if (bundleHeaderOffset > 0)
        {
            string bundleIssue = InspectSingleFileBundle(stream, fileLength, bundleHeaderOffset, ctx);
            if (bundleIssue != null) return bundleIssue;
        }

        return null;
    }

    private static long FindBundleHeaderOffset(Stream stream, long fileLength)
    {
        if (fileLength < BundleSignature.Length + 8) return -1;
        const int chunkSize = 65536;
        const int overlap = 48;
        byte[] buffer = new byte[chunkSize + overlap];
        int buffered = 0;
        long filePos = 0;
        stream.Position = 0;

        while (filePos < fileLength)
        {
            int toRead = (int)Math.Min(buffer.Length - buffered, fileLength - filePos);
            int read = stream.Read(buffer, buffered, toRead);
            if (read <= 0) break;
            int total = buffered + read;
            long chunkFileStart = filePos - buffered;

            int searchLimit = total - BundleSignature.Length;
            for (int i = 0; i <= searchLimit; i++)
            {
                if (buffer[i] != BundleSignature[0]) continue;
                bool matched = true;
                for (int j = 1; j < BundleSignature.Length; j++)
                {
                    if (buffer[i + j] != BundleSignature[j]) { matched = false; break; }
                }
                if (!matched) continue;

                long sigPos = chunkFileStart + i;
                if (sigPos < 8) continue;
                long offset;
                if (i >= 8)
                {
                    offset = BitConverter.ToInt64(buffer, i - 8);
                }
                else
                {
                    byte[] offBytes = ReadExactAt(stream, sigPos - 8, 8);
                    offset = BitConverter.ToInt64(offBytes, 0);
                    stream.Position = filePos + read;
                }
                if (offset == 0) continue;
                if (offset < 0 || offset >= fileLength)
                    throw new InvalidDataException("Invalid single-file bundle header offset.");
                return offset;
            }

            filePos += read;
            if (total >= overlap)
            {
                Buffer.BlockCopy(buffer, total - overlap, buffer, 0, overlap);
                buffered = overlap;
            }
            else
            {
                buffered = total;
            }
        }
        return -1;
    }

    private static long TryGetPeImageEnd(Stream stream, long fileLength)
    {
        if (fileLength < 0x40) return -1;
        byte[] dos = ReadExactAt(stream, 0, 0x40);
        if (dos[0] != 0x4D || dos[1] != 0x5A) return -1;
        int peOff = BitConverter.ToInt32(dos, 0x3C);
        if (peOff <= 0 || peOff + 24L > fileLength) return -1;
        byte[] coff = ReadExactAt(stream, peOff, 24);
        if (coff[0] != 0x50 || coff[1] != 0x45 || coff[2] != 0 || coff[3] != 0) return -1;
        ushort numSections = BitConverter.ToUInt16(coff, 6);
        ushort optSize = BitConverter.ToUInt16(coff, 20);
        long secOff = (long)peOff + 24L + optSize;
        long secTableLen = (long)numSections * 40L;
        if (secOff + secTableLen > fileLength) return -1;
        byte[] secBytes = ReadExactAt(stream, secOff, (int)secTableLen);
        long maxEnd = secOff + secTableLen;
        for (int i = 0; i < numSections; i++)
        {
            int s = i * 40;
            uint rawSize = BitConverter.ToUInt32(secBytes, s + 16);
            uint rawPtr = BitConverter.ToUInt32(secBytes, s + 20);
            long end = (long)rawPtr + (long)rawSize;
            if (end > maxEnd) maxEnd = end;
        }
        return maxEnd;
    }

    private static string InspectSingleFileBundle(Stream stream, long fileLength, long headerOffset, ScanContext ctx)
    {
        stream.Position = headerOffset;
        BinaryReader br = new BinaryReader(stream, Encoding.UTF8, true);
        uint major = br.ReadUInt32();
        uint minor = br.ReadUInt32();
        int fileCount = br.ReadInt32();
        if (major == 0 || major > 20 || minor > 20 || fileCount <= 0 || fileCount > MaxBundleEntries)
            throw new InvalidDataException("Invalid single-file bundle header.");

        ReadBundleString(br, fileLength); // bundleId
        if (major >= 2)
        {
            br.ReadInt64(); // depsJsonOffset
            br.ReadInt64(); // depsJsonSize
            br.ReadInt64(); // runtimeConfigJsonOffset
            br.ReadInt64(); // runtimeConfigJsonSize
            br.ReadUInt64(); // flags
        }

        long[] offsets = new long[fileCount];
        long[] sizes = new long[fileCount];
        long[] compressedSizes = new long[fileCount];
        string[] relPaths = new string[fileCount];
        long totalExpanded = 0;

        for (int i = 0; i < fileCount; i++)
        {
            long off = br.ReadInt64();
            long sz = br.ReadInt64();
            long csz = major >= 6 ? br.ReadInt64() : 0;
            br.ReadByte(); // FileType
            string relPath = ReadBundleString(br, fileLength);

            if (off < 0 || sz < 0 || csz < 0)
                throw new InvalidDataException("Negative single-file bundle entry bounds.");
            long storedLen = csz > 0 ? csz : sz;
            if (off + storedLen > fileLength)
                throw new InvalidDataException("Single-file bundle entry exceeds file length.");
            if (sz > ctx.MaxExpandedBytes - totalExpanded)
                throw new InvalidDataException("Single-file bundle expanded size exceeds limit.");
            totalExpanded += sz;

            string pathIssue = CheckText(relPath, false, false, false, true, ctx);
            if (pathIssue != null) return pathIssue;

            offsets[i] = off;
            sizes[i] = sz;
            compressedSizes[i] = csz;
            relPaths[i] = relPath;
        }

        if (ctx.PlayerBundle && Array.IndexOf(relPaths, "Arabic-Setup.dll") < 0)
            throw new InvalidDataException("Player bundle is missing the setup assembly.");

        for (int i = 0; i < fileCount; i++)
        {
            if (sizes[i] == 0) continue;
            if (sizes[i] > int.MaxValue) throw new InvalidDataException("Bundle entry too large.");
            byte[] payload;
            bool wasCompressed = compressedSizes[i] > 0;
            if (wasCompressed)
            {
                if (compressedSizes[i] > int.MaxValue) throw new InvalidDataException("Compressed bundle entry too large.");
                byte[] comp = ReadExactAt(stream, offsets[i], (int)compressedSizes[i]);
                payload = DecompressBundleEntry(comp, (int)sizes[i]);
                string rawIssue = CheckRawBytes(payload, false, true, true, ctx);
                if (rawIssue != null) return rawIssue;
            }
            else
            {
                payload = ReadExactAt(stream, offsets[i], (int)sizes[i]);
            }

            if (IsPeImage(payload))
            {
                string peIssue = InspectPe(relPaths[i], payload, 0, ctx);
                if (peIssue != null) return peIssue;
            }
            else if (IsBsjbImage(payload))
            {
                string pdbIssue = InspectPortablePdb(relPaths[i], payload, 0, ctx);
                if (pdbIssue != null) return pdbIssue;
            }
        }

        return null;
    }

    private static byte[] DecompressBundleEntry(byte[] comp, int expectedSize)
    {
        if (comp.Length == 0) throw new InvalidDataException("Empty compressed bundle entry.");
        int dataStart = 0;
        // .NET single-file bundle uses zlib framing (RFC 1950): 2-byte header (+4 if FDICT).
        if (comp.Length >= 6 && (comp[0] & 0x0F) == 8 && (((comp[0] << 8) | comp[1]) % 31) == 0)
        {
            dataStart = (comp[1] & 0x20) != 0 ? 6 : 2;
            if (dataStart >= comp.Length) throw new InvalidDataException("Truncated zlib header.");
        }
        return DecompressDeflateBounded(comp, dataStart, comp.Length - dataStart, expectedSize, expectedSize);
    }

    private static byte[] DecompressDeflateBounded(byte[] source, int offset, int count, int expectedSize, int maxSize)
    {
        if (expectedSize <= 0 || expectedSize > maxSize)
            throw new InvalidDataException("Invalid decompressed payload size.");
        if (offset < 0 || count <= 0 || offset + count > source.Length)
            throw new InvalidDataException("Invalid compressed payload bounds.");

        using (MemoryStream input = new MemoryStream(source, offset, count, false))
        using (DeflateStream deflate = new DeflateStream(input, CompressionMode.Decompress))
        using (MemoryStream output = new MemoryStream(expectedSize))
        {
            byte[] buf = new byte[16384];
            int total = 0;
            int read;
            while ((read = deflate.Read(buf, 0, buf.Length)) > 0)
            {
                total += read;
                if (total > expectedSize)
                    throw new InvalidDataException("Decompressed payload exceeded declared size.");
                output.Write(buf, 0, read);
            }
            if (total != expectedSize)
                throw new InvalidDataException("Decompressed payload size mismatch.");
            return output.ToArray();
        }
    }

    private static string InspectPe(string label, byte[] data, int depth, ScanContext ctx)
    {
        if (depth > MaxRecursionDepth)
            throw new InvalidDataException("Nested PE recursion limit exceeded.");
        if (!IsPeImage(data)) return null;

        int peOff = BitConverter.ToInt32(data, 0x3C);
        ushort numSections = BitConverter.ToUInt16(data, peOff + 6);
        ushort optSize = BitConverter.ToUInt16(data, peOff + 20);
        int optOff = peOff + 24;
        if (optSize < 96 || optOff + optSize > data.Length) return null;

        ushort magic = BitConverter.ToUInt16(data, optOff);
        int ddOff;
        if (magic == 0x20B) ddOff = optOff + 112;
        else if (magic == 0x10B) ddOff = optOff + 96;
        else return null;
        if (ddOff > optOff + optSize) return null;

        uint ddCount = BitConverter.ToUInt32(data, ddOff - 4);
        int secOff = optOff + optSize;
        if ((long)secOff + (long)numSections * 40L > data.Length) return null;

        uint[] secVAddr = new uint[numSections];
        uint[] secVSize = new uint[numSections];
        uint[] secRawSize = new uint[numSections];
        uint[] secRawPtr = new uint[numSections];
        for (int i = 0; i < numSections; i++)
        {
            int s = secOff + i * 40;
            secVSize[i] = BitConverter.ToUInt32(data, s + 8);
            secVAddr[i] = BitConverter.ToUInt32(data, s + 12);
            secRawSize[i] = BitConverter.ToUInt32(data, s + 16);
            secRawPtr[i] = BitConverter.ToUInt32(data, s + 20);
        }

        // 1. Debug Directory (DataDirectory[6]): CodeView RSDS (type 2) and EmbeddedPortablePdb MPDB (type 17).
        if (ddCount > 6 && ddOff + 7 * 8 <= optOff + optSize)
        {
            uint dbgRva = BitConverter.ToUInt32(data, ddOff + 6 * 8);
            uint dbgSize = BitConverter.ToUInt32(data, ddOff + 6 * 8 + 4);
            if (dbgRva != 0 && dbgSize >= 28)
            {
                int dbgOff = RvaToOffset(dbgRva, secVAddr, secVSize, secRawSize, secRawPtr);
                if (dbgOff < 0 || (long)dbgOff + dbgSize > data.Length)
                    throw new InvalidDataException("Invalid PE debug directory bounds.");

                int entryCount = (int)(dbgSize / 28);
                for (int i = 0; i < entryCount; i++)
                {
                    int e = dbgOff + i * 28;
                    uint type = BitConverter.ToUInt32(data, e + 12);
                    uint size = BitConverter.ToUInt32(data, e + 16);
                    uint ptr = BitConverter.ToUInt32(data, e + 24);

                    if (type == 2 && size > 24)
                    {
                        if (ptr == 0 || (long)ptr + size > data.Length)
                            throw new InvalidDataException("Invalid CodeView debug directory bounds.");
                        if (data[ptr] == 'R' && data[ptr + 1] == 'S' && data[ptr + 2] == 'D' && data[ptr + 3] == 'S')
                        {
                            int pStart = (int)ptr + 24;
                            int pEnd = pStart;
                            int pLimit = (int)(ptr + size);
                            while (pEnd < pLimit && data[pEnd] != 0) pEnd++;
                            string pdbPath = Encoding.UTF8.GetString(data, pStart, pEnd - pStart);
                            bool allowDepPdb = depth == 0 && IsKnownDependencyPdbPath(pdbPath, ctx.DependencyPdbDigests);
                            string cvIssue = CheckText(pdbPath, allowDepPdb, false, false, true, ctx);
                            if (cvIssue != null) return cvIssue + " in debug metadata";
                        }
                    }
                    else if (type == 17)
                    {
                        if (size < 8 || ptr == 0 || (long)ptr + size > data.Length)
                            throw new InvalidDataException("Invalid EmbeddedPortablePdb debug directory bounds.");
                        if (data[ptr] != 'M' || data[ptr + 1] != 'P' || data[ptr + 2] != 'D' || data[ptr + 3] != 'B')
                            throw new InvalidDataException("Invalid MPDB signature.");
                        int uncompSize = BitConverter.ToInt32(data, (int)ptr + 4);
                        byte[] pdbBytes = DecompressDeflateBounded(data, (int)ptr + 8, (int)size - 8, uncompSize, MaxPortablePdbBytes);
                        string mpdbIssue = InspectPortablePdb(label, pdbBytes, depth, ctx);
                        if (mpdbIssue != null) return mpdbIssue;
                    }
                }
            }
        }

        // 2. CLR COR20 Header (DataDirectory[14]) -> ManifestResource table (0x28).
        if (ddCount > 14 && ddOff + 15 * 8 <= optOff + optSize)
        {
            uint cliRva = BitConverter.ToUInt32(data, ddOff + 14 * 8);
            uint cliSize = BitConverter.ToUInt32(data, ddOff + 14 * 8 + 4);
            if (cliRva != 0 && cliSize >= 72)
            {
                int cliOff = RvaToOffset(cliRva, secVAddr, secVSize, secRawSize, secRawPtr);
                if (cliOff >= 0 && cliOff + 72 <= data.Length)
                {
                    uint mdRva = BitConverter.ToUInt32(data, cliOff + 8);
                    uint mdSize = BitConverter.ToUInt32(data, cliOff + 12);
                    uint resRva = BitConverter.ToUInt32(data, cliOff + 24);
                    uint resSize = BitConverter.ToUInt32(data, cliOff + 28);
                    if (mdRva != 0 && resRva != 0 && resSize >= 4)
                    {
                        int mdOff = RvaToOffset(mdRva, secVAddr, secVSize, secRawSize, secRawPtr);
                        int resOff = RvaToOffset(resRva, secVAddr, secVSize, secRawSize, secRawPtr);
                        if (mdOff < 0 || resOff < 0 || (long)mdOff + mdSize > data.Length || (long)resOff + resSize > data.Length)
                            throw new InvalidDataException("Invalid CLR metadata or resource directory bounds.");

                        List<ManifestResourceEntry> resources = ReadManifestResources(data, mdOff, (int)mdSize);
                        long resEnd = (long)resOff + resSize;
                        for (int i = 0; i < resources.Count; i++)
                        {
                            ManifestResourceEntry res = resources[i];
                            string nameIssue = CheckText(res.Name, false, false, false, true, ctx);
                            if (nameIssue != null) return nameIssue;

                            long pos = (long)resOff + res.Offset;
                            if (pos < resOff || pos + 4 > resEnd)
                                throw new InvalidDataException("Invalid embedded manifest resource offset.");
                            uint rLen = BitConverter.ToUInt32(data, (int)pos);
                            if (pos + 4L + rLen > resEnd)
                                throw new InvalidDataException("Invalid embedded manifest resource length.");
                            // The embedded player is a complete .NET app. Inspect its host, all bundle
                            // entries and nested resources with the same pinned dependency digests.
                            if (label == "Locara.Desktop.dll" && res.Name == "Locara.PlayerSetup" && depth == 0)
                            {
                                if (ctx.PlayerBundle || rLen < 64 || rLen > ctx.MaxExpandedBytes)
                                    throw new InvalidDataException("Invalid nested player bundle.");
                                using (MemoryStream player = new MemoryStream(data, (int)pos + 4, (int)rLen, false))
                                {
                                    if (player.ReadByte() != 'M' || player.ReadByte() != 'Z')
                                        throw new InvalidDataException("Invalid player executable.");
                                    player.Position = 0;
                                    ctx.PlayerBundle = true;
                                    try
                                    {
                                        string playerIssue = InspectApp(player, ctx);
                                        if (playerIssue != null) return playerIssue + " in player setup";
                                    }
                                    finally { ctx.PlayerBundle = false; }
                                }
                                continue;
                            }
                            if (rLen == 0) continue;

                            int payloadStart = (int)pos + 4;
                            if (rLen > 0x40 && data[payloadStart] == 0x4D && data[payloadStart + 1] == 0x5A)
                            {
                                byte[] nested = new byte[rLen];
                                Buffer.BlockCopy(data, payloadStart, nested, 0, (int)rLen);
                                if (IsPeImage(nested))
                                {
                                    string nestedIssue = InspectPe(label + "::" + res.Name, nested, depth + 1, ctx);
                                    if (nestedIssue != null) return nestedIssue;
                                }
                            }
                            else if (rLen >= 20 && BitConverter.ToUInt32(data, payloadStart) == BsjbMagic)
                            {
                                byte[] nestedPdb = new byte[rLen];
                                Buffer.BlockCopy(data, payloadStart, nestedPdb, 0, (int)rLen);
                                string pdbIssue = InspectPortablePdb(label + "::" + res.Name, nestedPdb, depth + 1, ctx);
                                if (pdbIssue != null) return pdbIssue;
                            }
                        }
                    }
                }
            }
        }

        return null;
    }

    private static string InspectPortablePdb(string label, byte[] pdbBytes, int depth, ScanContext ctx)
    {
        if (!IsBsjbImage(pdbBytes))
            throw new InvalidDataException("Embedded Portable PDB does not start with BSJB metadata header.");

        string pdbHash = ComputeSha256Hex(pdbBytes);
        bool isAllowedDependencyPdb = depth == 0 &&
            ctx.DependencyEmbeddedPdbDigests.Contains(label.ToLowerInvariant() + ":" + pdbHash);

        // 1. Reconstruct every Portable PDB Document table (0x30) path from #~ + #Blob.
        List<string> documents = ExtractPortablePdbDocuments(pdbBytes);
        for (int i = 0; i < documents.Count; i++)
        {
            string docIssue = CheckText(documents[i], isAllowedDependencyPdb, false, false, true, ctx);
            if (docIssue != null) return docIssue + " in embedded debug symbols";
        }

        // 2. Scan raw decompressed Portable PDB bytes (catches SourceLink JSON, credentials, local identity, CompilationOptions, EmbeddedSource).
        string rawIssue = CheckRawBytes(pdbBytes, isAllowedDependencyPdb, false, false, ctx);
        if (rawIssue != null) return rawIssue + " in embedded debug symbols";

        // 3. Also scan JSON-unescaped text so escaped Windows/POSIX paths in SourceLink JSON (e.g. "Q:\\dir\\*") are caught.
        string latin = Latin1.GetString(pdbBytes);
        if (latin.IndexOf("\\\\", StringComparison.Ordinal) >= 0 || latin.IndexOf("\\/", StringComparison.Ordinal) >= 0)
        {
            string unescaped = latin.Replace("\\\\", "\\").Replace("\\/", "/").Replace("\\*\"", "\"").Replace("/*\"", "\"");
            string jsonIssue = CheckText(unescaped, isAllowedDependencyPdb, false, false, true, ctx);
            if (jsonIssue != null) return jsonIssue + " in embedded debug symbols";
        }

        return null;
    }

    private static List<string> ExtractPortablePdbDocuments(byte[] pdb)
    {
        List<string> result = new List<string>();
        if (pdb.Length < 20 || BitConverter.ToUInt32(pdb, 0) != BsjbMagic)
            throw new InvalidDataException("Invalid Portable PDB header.");
        int verLen = BitConverter.ToInt32(pdb, 12);
        if (verLen < 0 || 16L + verLen + 4L > pdb.Length)
            throw new InvalidDataException("Invalid Portable PDB version length.");
        int pos = 16 + verLen + 2; // skip flags
        ushort streamCount = BitConverter.ToUInt16(pdb, pos);
        pos += 2;

        int tablesOff = -1, tablesSize = 0;
        int blobOff = -1, blobSize = 0;
        for (int i = 0; i < streamCount; i++)
        {
            if (pos + 8 > pdb.Length) throw new InvalidDataException("Truncated Portable PDB stream header.");
            int sOff = BitConverter.ToInt32(pdb, pos);
            int sSize = BitConverter.ToInt32(pdb, pos + 4);
            pos += 8;
            int ns = pos;
            while (pos < pdb.Length && pdb[pos] != 0) pos++;
            if (pos >= pdb.Length) throw new InvalidDataException("Unterminated Portable PDB stream name.");
            string sName = Encoding.ASCII.GetString(pdb, ns, pos - ns);
            pos = (pos + 4) & ~3;
            if (sOff < 0 || sSize < 0 || (long)sOff + sSize > pdb.Length)
                throw new InvalidDataException("Invalid Portable PDB stream bounds.");
            if (sName == "#~") { tablesOff = sOff; tablesSize = sSize; }
            else if (sName == "#Blob") { blobOff = sOff; blobSize = sSize; }
        }
        if (tablesOff < 0 || blobOff < 0 || tablesSize < 24)
            throw new InvalidDataException("Missing #~ or #Blob stream in Portable PDB.");

        byte heapSizes = pdb[tablesOff + 6];
        int blobIdxSize = (heapSizes & 0x04) != 0 ? 4 : 2;
        int guidIdxSize = (heapSizes & 0x02) != 0 ? 4 : 2;
        ulong validMask = BitConverter.ToUInt64(pdb, tablesOff + 8);
        int tPos = tablesOff + 24;
        int tablesEnd = tablesOff + tablesSize;

        int[] rowCounts = new int[64];
        for (int t = 0; t < 64; t++)
        {
            if (((validMask >> t) & 1UL) != 0)
            {
                if (tPos + 4 > tablesEnd) throw new InvalidDataException("Truncated Portable PDB row counts.");
                rowCounts[t] = BitConverter.ToInt32(pdb, tPos);
                if (rowCounts[t] < 0) throw new InvalidDataException("Negative Portable PDB row count.");
                tPos += 4;
            }
        }
        for (int t = 0; t < 0x30; t++)
        {
            if (rowCounts[t] != 0)
                throw new InvalidDataException("Unexpected non-debug metadata table in Portable PDB.");
        }

        int docCount = rowCounts[0x30];
        int rowSize = blobIdxSize + guidIdxSize + blobIdxSize + guidIdxSize;
        if ((long)tPos + (long)docCount * rowSize > tablesEnd)
            throw new InvalidDataException("Truncated Portable PDB Document table.");

        int blobEnd = blobOff + blobSize;
        for (int i = 0; i < docCount; i++)
        {
            int r = tPos + i * rowSize;
            int nameBlobIdx = blobIdxSize == 4 ? BitConverter.ToInt32(pdb, r) : BitConverter.ToUInt16(pdb, r);
            if (nameBlobIdx <= 0) continue;
            if (nameBlobIdx >= blobSize) throw new InvalidDataException("Invalid Document name blob index.");

            int bp = blobOff + nameBlobIdx;
            int bLen = ReadCompressedUInt(pdb, ref bp, blobEnd);
            if (bLen == 0) continue;
            int entryEnd = bp + bLen;
            if (entryEnd > blobEnd) throw new InvalidDataException("Truncated Document name blob.");

            char sep = (char)pdb[bp++];
            StringBuilder sb = new StringBuilder();
            bool first = true;
            while (bp < entryEnd)
            {
                int partIdx = ReadCompressedUInt(pdb, ref bp, entryEnd);
                if (!first) sb.Append(sep);
                first = false;
                if (partIdx > 0)
                {
                    if (partIdx >= blobSize) throw new InvalidDataException("Invalid Document segment blob index.");
                    int pp = blobOff + partIdx;
                    int pLen = ReadCompressedUInt(pdb, ref pp, blobEnd);
                    if (pp + pLen > blobEnd) throw new InvalidDataException("Truncated Document segment blob.");
                    sb.Append(Encoding.UTF8.GetString(pdb, pp, pLen));
                }
            }
            result.Add(sb.ToString());
        }
        return result;
    }

    private static List<ManifestResourceEntry> ReadManifestResources(byte[] pe, int mdOff, int mdSize)
    {
        List<ManifestResourceEntry> list = new List<ManifestResourceEntry>();
        int mdEnd = mdOff + mdSize;
        if (mdSize < 20 || BitConverter.ToUInt32(pe, mdOff) != BsjbMagic)
            throw new InvalidDataException("Invalid CLR metadata header.");
        int verLen = BitConverter.ToInt32(pe, mdOff + 12);
        if (verLen < 0 || (long)mdOff + 16L + verLen + 4L > mdEnd)
            throw new InvalidDataException("Invalid CLR metadata version length.");
        int pos = mdOff + 16 + verLen + 2;
        ushort streamCount = BitConverter.ToUInt16(pe, pos);
        pos += 2;

        int tablesOff = -1, tablesSize = 0;
        int stringsOff = -1, stringsSize = 0;
        for (int i = 0; i < streamCount; i++)
        {
            if (pos + 8 > mdEnd) throw new InvalidDataException("Truncated CLR metadata stream header.");
            int sOff = BitConverter.ToInt32(pe, pos);
            int sSize = BitConverter.ToInt32(pe, pos + 4);
            pos += 8;
            int ns = pos;
            while (pos < mdEnd && pe[pos] != 0) pos++;
            if (pos >= mdEnd) throw new InvalidDataException("Unterminated CLR metadata stream name.");
            string sName = Encoding.ASCII.GetString(pe, ns, pos - ns);
            pos = (pos + 4) & ~3;
            if (sOff < 0 || sSize < 0 || (long)mdOff + sOff + sSize > mdEnd)
                throw new InvalidDataException("Invalid CLR metadata stream bounds.");
            if (sName == "#~" || sName == "#-") { tablesOff = mdOff + sOff; tablesSize = sSize; }
            else if (sName == "#Strings") { stringsOff = mdOff + sOff; stringsSize = sSize; }
        }
        if (tablesOff < 0 || stringsOff < 0 || tablesSize < 24)
            throw new InvalidDataException("Missing #~/#- or #Strings stream in CLR metadata.");

        byte heapSizes = pe[tablesOff + 6];
        int strSz = (heapSizes & 0x01) != 0 ? 4 : 2;
        int guidSz = (heapSizes & 0x02) != 0 ? 4 : 2;
        int blobSz = (heapSizes & 0x04) != 0 ? 4 : 2;
        ulong valid = BitConverter.ToUInt64(pe, tablesOff + 8);
        int tPos = tablesOff + 24;
        int tablesEnd = tablesOff + tablesSize;

        int[] rows = new int[64];
        for (int t = 0; t < 64; t++)
        {
            if (((valid >> t) & 1UL) != 0)
            {
                if (tPos + 4 > tablesEnd) throw new InvalidDataException("Truncated CLR metadata table row counts.");
                rows[t] = BitConverter.ToInt32(pe, tPos);
                if (rows[t] < 0) throw new InvalidDataException("Invalid negative CLR metadata table row count.");
                tPos += 4;
            }
        }
        if (rows[0x28] == 0) return list;

        int typeDefOrRef = CodedSize(rows, 2, new int[] { 0x02, 0x01, 0x1B });
        int hasConstant = CodedSize(rows, 2, new int[] { 0x04, 0x08, 0x17 });
        int hasCustomAttr = CodedSize(rows, 5, new int[] { 0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B, 0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B });
        int hasFieldMarshal = CodedSize(rows, 1, new int[] { 0x04, 0x08 });
        int hasDeclSecurity = CodedSize(rows, 2, new int[] { 0x02, 0x06, 0x20 });
        int memberRefParent = CodedSize(rows, 3, new int[] { 0x02, 0x01, 0x1A, 0x06, 0x1B });
        int hasSemantics = CodedSize(rows, 1, new int[] { 0x14, 0x17 });
        int methodDefOrRef = CodedSize(rows, 1, new int[] { 0x06, 0x0A });
        int memberForwarded = CodedSize(rows, 1, new int[] { 0x04, 0x06 });
        int impl = CodedSize(rows, 2, new int[] { 0x26, 0x23, 0x27 });
        int customAttrType = CodedSize(rows, 3, new int[] { 0x06, 0x0A });
        int resScope = CodedSize(rows, 2, new int[] { 0x00, 0x1A, 0x23, 0x01 });

        int[] rowSizes = new int[0x29];
        rowSizes[0x00] = 2 + strSz + guidSz * 3;
        rowSizes[0x01] = resScope + strSz * 2;
        rowSizes[0x02] = 4 + strSz * 2 + typeDefOrRef + TidSize(rows, 0x04) + TidSize(rows, 0x06);
        rowSizes[0x03] = TidSize(rows, 0x04);
        rowSizes[0x04] = 2 + strSz + blobSz;
        rowSizes[0x05] = TidSize(rows, 0x06);
        rowSizes[0x06] = 4 + 2 + 2 + strSz + blobSz + TidSize(rows, 0x08);
        rowSizes[0x07] = TidSize(rows, 0x08);
        rowSizes[0x08] = 2 + 2 + strSz;
        rowSizes[0x09] = TidSize(rows, 0x02) + typeDefOrRef;
        rowSizes[0x0A] = memberRefParent + strSz + blobSz;
        rowSizes[0x0B] = 2 + hasConstant + blobSz;
        rowSizes[0x0C] = hasCustomAttr + customAttrType + blobSz;
        rowSizes[0x0D] = hasFieldMarshal + blobSz;
        rowSizes[0x0E] = 2 + hasDeclSecurity + blobSz;
        rowSizes[0x0F] = 2 + 4 + TidSize(rows, 0x02);
        rowSizes[0x10] = 4 + TidSize(rows, 0x04);
        rowSizes[0x11] = blobSz;
        rowSizes[0x12] = TidSize(rows, 0x02) + TidSize(rows, 0x14);
        rowSizes[0x13] = TidSize(rows, 0x14);
        rowSizes[0x14] = 2 + strSz + typeDefOrRef;
        rowSizes[0x15] = TidSize(rows, 0x02) + TidSize(rows, 0x17);
        rowSizes[0x16] = TidSize(rows, 0x17);
        rowSizes[0x17] = 2 + strSz + blobSz;
        rowSizes[0x18] = 2 + TidSize(rows, 0x06) + hasSemantics;
        rowSizes[0x19] = TidSize(rows, 0x02) + methodDefOrRef * 2;
        rowSizes[0x1A] = strSz;
        rowSizes[0x1B] = blobSz;
        rowSizes[0x1C] = 2 + memberForwarded + strSz + TidSize(rows, 0x1A);
        rowSizes[0x1D] = 4 + TidSize(rows, 0x04);
        rowSizes[0x1E] = 4 + 4;
        rowSizes[0x1F] = 4;
        rowSizes[0x20] = 4 + 8 + 4 + blobSz + strSz * 2;
        rowSizes[0x21] = 4;
        rowSizes[0x22] = 4 * 3;
        rowSizes[0x23] = 8 + 4 + blobSz + strSz * 2 + blobSz;
        rowSizes[0x24] = 4 + TidSize(rows, 0x23);
        rowSizes[0x25] = 4 * 3 + TidSize(rows, 0x23);
        rowSizes[0x26] = 4 + strSz + blobSz;
        rowSizes[0x27] = 4 + 4 + strSz * 2 + impl;
        rowSizes[0x28] = 4 + 4 + strSz + impl;

        long cur = tPos;
        for (int t = 0; t < 0x28; t++) cur += (long)rows[t] * rowSizes[t];
        if (cur + (long)rows[0x28] * rowSizes[0x28] > tablesEnd)
            throw new InvalidDataException("Truncated CLR ManifestResource table.");

        int stringsEnd = stringsOff + stringsSize;
        for (int i = 0; i < rows[0x28]; i++)
        {
            int r = (int)cur + i * rowSizes[0x28];
            uint offset = BitConverter.ToUInt32(pe, r);
            int nameIdx = strSz == 4 ? BitConverter.ToInt32(pe, r + 8) : BitConverter.ToUInt16(pe, r + 8);
            int implVal = impl == 4 ? BitConverter.ToInt32(pe, r + 8 + strSz) : BitConverter.ToUInt16(pe, r + 8 + strSz);
            if (implVal != 0) continue; // embedded in this assembly only
            if (nameIdx < 0 || nameIdx >= stringsSize)
                throw new InvalidDataException("Invalid CLR ManifestResource name index.");
            int np = stringsOff + nameIdx;
            int ne = np;
            while (ne < stringsEnd && pe[ne] != 0) ne++;
            ManifestResourceEntry entry = new ManifestResourceEntry();
            entry.Name = Encoding.UTF8.GetString(pe, np, ne - np);
            entry.Offset = offset;
            list.Add(entry);
        }
        return list;
    }

    private static string CheckRawBytes(byte[] bytes, bool allowMachinePath, bool allowNativeSource, bool allowDependencyPdb, ScanContext ctx)
    {
        if (bytes == null || bytes.Length == 0) return null;
        string single = Latin1.GetString(bytes);
        string issue = CheckText(single, allowMachinePath, allowNativeSource, allowDependencyPdb, true, ctx);
        if (issue != null) return issue;

        for (int offset = 0; offset <= 1; offset++)
        {
            int charLen = (bytes.Length - offset) / 2;
            if (charLen <= 0) continue;
            string wide = Encoding.Unicode.GetString(bytes, offset, charLen * 2);
            issue = CheckText(wide, allowMachinePath, allowNativeSource, false, false, ctx);
            if (issue != null) return issue;
        }
        return null;
    }

    private static string CheckText(
        string text,
        bool allowMachinePath,
        bool allowNativeSource,
        bool allowDependencyPdb,
        bool singleByte,
        ScanContext ctx)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (ctx.Credential.IsMatch(text)) return "credential pattern";
        if (ctx.LocalIdentity.IsMatch(text)) return "local identity or workspace path";
        if (allowMachinePath) return null;

        for (Match hit = ctx.MachinePath.Match(text); hit.Success; hit = hit.NextMatch())
        {
            if (allowNativeSource && ctx.KnownNativeSource.IsMatch(text, hit.Index)) continue;
            if (allowDependencyPdb && singleByte && IsCodeViewDependencyPdb(text, hit.Index, ctx.DependencyPdbDigests)) continue;
            return "absolute machine path";
        }
        return null;
    }

    private static bool IsCodeViewDependencyPdb(string text, int start, HashSet<string> digests)
    {
        if (start < 24 || string.CompareOrdinal(text, start - 24, "RSDS", 0, 4) != 0) return false;
        int end = text.IndexOf('\0', start, Math.Min(300, text.Length - start));
        if (end < 0) return false;
        string pdbPath = text.Substring(start, end - start);
        return IsKnownDependencyPdbPath(pdbPath, digests);
    }

    private static bool IsKnownDependencyPdbPath(string pdbPath, HashSet<string> digests)
    {
        if (string.IsNullOrEmpty(pdbPath) || !pdbPath.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            return false;
        string digest = ComputeSha256Hex(Encoding.ASCII.GetBytes(pdbPath.ToLowerInvariant()));
        return digests.Contains(digest);
    }

    private static string ComputeSha256Hex(byte[] data)
    {
        using (SHA256 sha = SHA256.Create())
        {
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }

    private static bool IsPeImage(byte[] data)
    {
        if (data == null || data.Length < 0x40 || data[0] != 0x4D || data[1] != 0x5A) return false;
        int peOff = BitConverter.ToInt32(data, 0x3C);
        if (peOff <= 0 || peOff + 24 > data.Length) return false;
        return data[peOff] == 0x50 && data[peOff + 1] == 0x45 && data[peOff + 2] == 0 && data[peOff + 3] == 0;
    }

    private static bool IsBsjbImage(byte[] data)
    {
        return data != null && data.Length >= 20 && BitConverter.ToUInt32(data, 0) == BsjbMagic;
    }

    private static int RvaToOffset(uint rva, uint[] vAddr, uint[] vSize, uint[] rawSize, uint[] rawPtr)
    {
        for (int i = 0; i < vAddr.Length; i++)
        {
            uint size = vSize[i] > rawSize[i] ? vSize[i] : rawSize[i];
            if (rva >= vAddr[i] && rva < vAddr[i] + size)
            {
                long off = (long)rawPtr[i] + (long)(rva - vAddr[i]);
                if (off >= 0 && off <= int.MaxValue) return (int)off;
            }
        }
        return -1;
    }

    private static int ReadCompressedUInt(byte[] data, ref int pos, int limit)
    {
        if (pos >= limit) throw new InvalidDataException("Truncated compressed integer.");
        byte b0 = data[pos++];
        if ((b0 & 0x80) == 0) return b0;
        if (pos >= limit) throw new InvalidDataException("Truncated compressed integer.");
        byte b1 = data[pos++];
        if ((b0 & 0xC0) == 0x80) return ((b0 & 0x3F) << 8) | b1;
        if (pos + 2 > limit) throw new InvalidDataException("Truncated compressed integer.");
        byte b2 = data[pos++];
        byte b3 = data[pos++];
        return ((b0 & 0x1F) << 24) | (b1 << 16) | (b2 << 8) | b3;
    }

    private static string ReadBundleString(BinaryReader br, long fileLength)
    {
        int len = 0;
        int shift = 0;
        byte b;
        do
        {
            if (shift > 28) throw new InvalidDataException("Invalid 7-bit string length.");
            b = br.ReadByte();
            len |= (b & 0x7F) << shift;
            shift += 7;
        } while ((b & 0x80) != 0);
        if (len < 0 || len > 4096 || br.BaseStream.Position + len > fileLength)
            throw new InvalidDataException("Invalid bundle string length.");
        return Encoding.UTF8.GetString(br.ReadBytes(len));
    }

    private static byte[] ReadExactAt(Stream stream, long offset, int count)
    {
        stream.Position = offset;
        byte[] buf = new byte[count];
        int total = 0;
        while (total < count)
        {
            int read = stream.Read(buf, total, count - total);
            if (read <= 0) throw new InvalidDataException("Unexpected end of executable stream.");
            total += read;
        }
        return buf;
    }

    private static int TidSize(int[] rows, int table)
    {
        return rows[table] < 65536 ? 2 : 4;
    }

    private static int CodedSize(int[] rows, int tagBits, int[] tables)
    {
        int max = 0;
        for (int i = 0; i < tables.Length; i++)
        {
            int t = tables[i];
            if (t >= 0 && rows[t] > max) max = rows[t];
        }
        return max < (1 << (16 - tagBits)) ? 2 : 4;
    }
}
'@
}

function Find-PackageEntryIssue([IO.Stream]$Stream, [long]$ExpectedLength, [bool]$Executable) {
    $streamBytes = 0L
    $buffer = [byte[]]::new(65536 + 2 * $contextBytes)
    $start = 0
    $count = 0
    $tempPath = $null
    $tempStream = $null
    try {
        if ($Executable) {
            $tempPath = Join-Path ([IO.Path]::GetTempPath()) ('locara-pkg-scan-' + [guid]::NewGuid().ToString('N') + '.bin')
            $tempStream = [IO.File]::Open($tempPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        }
        do {
            while ($count -lt $buffer.Length) {
                $read = $Stream.Read($buffer, $count, $buffer.Length - $count)
                if ($read -eq 0) { break }
                $streamBytes += $read
                if ($streamBytes -gt $ExpectedLength) { throw "Invalid entry size." }
                if ($null -ne $tempStream) { $tempStream.Write($buffer, $count, $read) }
                $count += $read
            }
            $last = $count -lt $buffer.Length
            $end = if ($last) { $count } else { $count - $contextBytes }

            $text = $bytesToText.GetString($buffer, 0, $count)
            $issue = Find-PackageTextIssue $text $start $end $Executable $true
            if ($issue) { return $issue }
            foreach ($offset in 0, 1) {
                $length = [int][Math]::Floor(($count - $offset) / 2)
                if ($length -le 0) { continue }
                $text = [Text.Encoding]::Unicode.GetString($buffer, $offset, 2 * $length)
                $firstChar = [Math]::Max(0, [int][Math]::Ceiling(($start - $offset) / 2))
                $endChar = [Math]::Min($length, [int][Math]::Ceiling(($end - $offset) / 2))
                $issue = Find-PackageTextIssue $text $firstChar $endChar $Executable $false
                if ($issue) { return $issue }
            }

            if (!$last) {
                # Delay the trailing context until the next scan. Keep the same amount
                # of leading context for boundaries and CodeView signatures.
                [Array]::Copy($buffer, $count - 2 * $contextBytes, $buffer, 0, 2 * $contextBytes)
                $count = 2 * $contextBytes
                $start = $contextBytes
            }
        } until ($last)
        if ($streamBytes -ne $ExpectedLength) { throw "Invalid entry size." }

        if ($null -ne $tempStream) {
            $tempStream.Flush()
            $tempStream.Position = 0
            $deepIssue = [LocaraPackageBinaryInspector]::InspectExecutable(
                $tempStream,
                $credential,
                $localIdentity,
                $machinePath,
                $knownNativeSource,
                [string[]]$dependencyPdbDigests,
                [string[]]$dependencyEmbeddedPdbDigests,
                $maxExpandedBytes
            )
            if ($deepIssue) { return $deepIssue }
        }
    }
    finally {
        if ($null -ne $tempStream) { $tempStream.Dispose() }
        if ($null -ne $tempPath -and [IO.File]::Exists($tempPath)) { [IO.File]::Delete($tempPath) }
    }
}

if ([IO.Path]::GetFileName($ArchivePath) -cne $packageName) {
    throw 'Unexpected Windows package archive name.'
}
$archiveItem = Get-Item -LiteralPath $ArchivePath -ErrorAction SilentlyContinue
if ($archiveItem -isnot [IO.FileInfo]) { throw 'Windows package archive is missing.' }

try { $checksum = [IO.File]::OpenRead($archiveItem.FullName + '.sha256') }
catch { throw 'Windows package checksum could not be opened.' }
try {
    $linePattern = '\A(?<digest>[0-9a-f]{64})  ' + [regex]::Escape($packageName) + '\r?\n\z'
    $lineLength = 64 + 2 + $packageName.Length
    if ($checksum.Length -lt ($lineLength + 1) -or $checksum.Length -gt ($lineLength + 2)) {
        throw 'Invalid Windows package checksum format.'
    }
    $reader = [IO.StreamReader]::new($checksum, [Text.Encoding]::ASCII, $false)
    try { $checksumMatch = [regex]::Match($reader.ReadToEnd(), $linePattern) }
    finally { $reader.Dispose() }
    if (!$checksumMatch.Success) { throw 'Invalid Windows package checksum format.' }
}
finally { $checksum.Dispose() }

Add-Type -AssemblyName System.IO.Compression
try { $archive = [IO.File]::OpenRead($archiveItem.FullName) }
catch { throw 'Windows package archive could not be opened.' }
try {
    if ($archive.Length -gt $maxArchiveBytes) { throw "Windows package archive exceeds the download size limit." }
    $archiveDigest = (Get-FileHash -InputStream $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($archiveDigest -cne $checksumMatch.Groups['digest'].Value) {
        throw 'Windows package SHA-256 mismatch.'
    }
    $archive.Position = 0
    try { $zip = [IO.Compression.ZipArchive]::new($archive, [IO.Compression.ZipArchiveMode]::Read, $true) }
    catch { throw 'Invalid Windows package ZIP.' }
    try {
        $remaining = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $remaining.UnionWith([string[]]$expectedEntries)
        try { $entries = $zip.Entries }
        catch { throw 'Invalid Windows package ZIP.' }
        if ($entries.Count -ne $expectedEntries.Count) { throw 'Unexpected Windows package entries.' }
        $totalExpanded = 0L
        foreach ($entry in $entries) {
            if (!$remaining.Remove($entry.FullName)) { throw 'Unexpected Windows package entries.' }
            if ($entry.Length -le 0 -or $entry.Length -gt ($maxExpandedBytes - $totalExpanded)) {
                throw "Invalid Windows package expanded size."
            }
            $totalExpanded += $entry.Length
        }
        $repoVersion = $ExpectedVersion
        if ([string]::IsNullOrWhiteSpace($repoVersion)) {
            $propsPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'Directory.Build.props'
            if ([IO.File]::Exists($propsPath)) {
                $propsXml = [xml](Get-Content -LiteralPath $propsPath -Raw)
                $repoVersion = $propsXml.Project.PropertyGroup.Version.InnerText
            }
        }
        foreach ($entry in $entries) {
            try {
                $content = $entry.Open()
                try { $issue = Find-PackageEntryIssue $content $entry.Length ($entry.FullName -ceq 'Locara.Desktop.exe') }
                finally { $content.Dispose() }
            }
            catch { throw "Windows package entry could not be scanned ($($entry.FullName))." }
            if ($issue) { throw "Potential $issue in Windows package entry $($entry.FullName)." }

            if ($entry.FullName -ceq 'Windows-Release.md' -and ![string]::IsNullOrWhiteSpace($repoVersion)) {
                $docStream = $entry.Open()
                try {
                    $docReader = [IO.StreamReader]::new($docStream, [Text.Encoding]::UTF8, $true)
                    try { $docText = $docReader.ReadToEnd() }
                    finally { $docReader.Dispose() }
                }
                finally { $docStream.Dispose() }

                $versionMatches = [regex]::Matches($docText, '\u0646\u0633\u062E\u0629\s+(?<ver>\d+\.\d+\.\d+)')
                foreach ($m in $versionMatches) {
                    if ($m.Groups['ver'].Value -cne $repoVersion) {
                        throw "Windows-Release.md references stale version $($m.Groups['ver'].Value); expected $repoVersion."
                    }
                }
                if (![string]::IsNullOrWhiteSpace($ExpectedVersion) -and $versionMatches.Count -eq 0) {
                    throw "Windows-Release.md is missing expected release version $ExpectedVersion."
                }
            }
        }
    }
    finally { $zip.Dispose() }
}
finally { $archive.Dispose() }

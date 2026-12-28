[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$verify = Join-Path $PSScriptRoot 'Test-WindowsPackage.ps1'
$entries = @('Locara.Desktop.exe', 'LICENSE', 'THIRD-PARTY-LICENSES.txt', 'Windows-Release.md')
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('locara-package-test-' + [guid]::NewGuid().ToString('N'))
$archive = Join-Path $fixture 'Locara-windows-x64.zip'
$sidecar = "$archive.sha256"
$ascii = [Text.Encoding]::ASCII

if (-not ('LocaraPackageFixtureBuilder' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

public static class LocaraPackageFixtureBuilder
{
    private static readonly byte[] BundleSignature = new byte[] {
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38,
        0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18,
        0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae
    };

    public static byte[] BuildPortablePdb(string[] documentPaths, string extraBlobText)
    {
        // Build #Blob heap: byte 0 is empty blob, then segment blobs, then document name blobs, then optional extra blob.
        MemoryStream blob = new MemoryStream();
        blob.WriteByte(0);

        List<int> docNameIndices = new List<int>();
        if (documentPaths != null)
        {
            for (int i = 0; i < documentPaths.Length; i++)
            {
                string path = documentPaths[i];
                char sep = path.IndexOf('\\') >= 0 ? '\\' : '/';
                string[] parts = path.Split(sep);
                int[] partIndices = new int[parts.Length];
                for (int p = 0; p < parts.Length; p++)
                {
                    if (parts[p].Length == 0) { partIndices[p] = 0; continue; }
                    partIndices[p] = (int)blob.Position;
                    byte[] utf8 = Encoding.UTF8.GetBytes(parts[p]);
                    WriteCompressedUInt(blob, utf8.Length);
                    blob.Write(utf8, 0, utf8.Length);
                }

                MemoryStream docEntry = new MemoryStream();
                docEntry.WriteByte((byte)sep);
                for (int p = 0; p < partIndices.Length; p++)
                    WriteCompressedUInt(docEntry, partIndices[p]);
                byte[] docBytes = docEntry.ToArray();

                docNameIndices.Add((int)blob.Position);
                WriteCompressedUInt(blob, docBytes.Length);
                blob.Write(docBytes, 0, docBytes.Length);
            }
        }
        if (!string.IsNullOrEmpty(extraBlobText))
        {
            byte[] extraBytes = Encoding.UTF8.GetBytes(extraBlobText);
            WriteCompressedUInt(blob, extraBytes.Length);
            blob.Write(extraBytes, 0, extraBytes.Length);
        }
        while ((blob.Length % 4) != 0) blob.WriteByte(0);
        byte[] blobBytes = blob.ToArray();

        // Build #~ stream containing Document table (0x30) only.
        MemoryStream tables = new MemoryStream();
        BinaryWriter tw = new BinaryWriter(tables);
        tw.Write((uint)0); // Reserved
        tw.Write((byte)2); // MajorVersion
        tw.Write((byte)0); // MinorVersion
        tw.Write((byte)0); // HeapSizes (2-byte indices)
        tw.Write((byte)1); // Reserved
        ulong validMask = docNameIndices.Count > 0 ? (1UL << 0x30) : 0UL;
        tw.Write(validMask);
        tw.Write((ulong)0); // Sorted
        if (docNameIndices.Count > 0)
        {
            tw.Write(docNameIndices.Count);
            for (int i = 0; i < docNameIndices.Count; i++)
            {
                tw.Write((ushort)docNameIndices[i]); // Name (#Blob)
                tw.Write((ushort)0); // HashAlgorithm (#GUID)
                tw.Write((ushort)0); // Hash (#Blob)
                tw.Write((ushort)0); // Language (#GUID)
            }
        }
        while ((tables.Length % 4) != 0) tables.WriteByte(0);
        byte[] tablesBytes = tables.ToArray();

        // Build BSJB root with 2 streams: #~ and #Blob.
        byte[] ver = Encoding.ASCII.GetBytes("PDB v1.0\0\0\0\0"); // 12 bytes
        int headerSize = 16 + ver.Length + 4 + (8 + 4) + (8 + 8); // 52 bytes
        int tablesOff = headerSize;
        int blobOff = tablesOff + tablesBytes.Length;

        MemoryStream pdb = new MemoryStream();
        BinaryWriter pw = new BinaryWriter(pdb);
        pw.Write((uint)0x424A5342); // BSJB
        pw.Write((ushort)1);
        pw.Write((ushort)1);
        pw.Write((uint)0);
        pw.Write(ver.Length);
        pw.Write(ver);
        pw.Write((ushort)0); // flags
        pw.Write((ushort)2); // stream count
        pw.Write(tablesOff);
        pw.Write(tablesBytes.Length);
        pw.Write(Encoding.ASCII.GetBytes("#~\0\0"));
        pw.Write(blobOff);
        pw.Write(blobBytes.Length);
        pw.Write(Encoding.ASCII.GetBytes("#Blob\0\0\0"));
        pw.Write(tablesBytes);
        pw.Write(blobBytes);
        return pdb.ToArray();
    }

    public static byte[] BuildPeWithMpdb(byte[] rawPdbBytes, bool corruptDeflate)
    {
        byte[] mpdbPayload;
        if (corruptDeflate)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter bw = new BinaryWriter(ms);
            bw.Write(Encoding.ASCII.GetBytes("MPDB"));
            bw.Write(rawPdbBytes.Length);
            bw.Write(new byte[] { 0xFF, 0xFE, 0xFD, 0xFC, 0x00, 0x01 });
            mpdbPayload = ms.ToArray();
        }
        else
        {
            byte[] compressed = CompressDeflate(rawPdbBytes);
            MemoryStream ms = new MemoryStream();
            BinaryWriter bw = new BinaryWriter(ms);
            bw.Write(Encoding.ASCII.GetBytes("MPDB"));
            bw.Write(rawPdbBytes.Length);
            bw.Write(compressed);
            mpdbPayload = ms.ToArray();
        }

        // Section layout at file offset 0x200 (RVA 0x2000):
        // +0: DebugDirectory (28 bytes)
        // +28: MPDB payload
        MemoryStream sec = new MemoryStream();
        BinaryWriter sw = new BinaryWriter(sec);
        sw.Write((uint)0); // Characteristics
        sw.Write((uint)0); // TimeDateStamp
        sw.Write((ushort)0x0100); // MajorVersion
        sw.Write((ushort)0x0100); // MinorVersion
        sw.Write((uint)17); // Type = EmbeddedPortablePdb
        sw.Write((uint)mpdbPayload.Length); // SizeOfData
        sw.Write((uint)(0x2000 + 28)); // AddressOfRawData
        sw.Write((uint)(0x200 + 28)); // PointerToRawData
        sw.Write(mpdbPayload);
        return WrapSingleSectionPe(sec.ToArray(), 0x2000, 28, 0, 0);
    }

    public static byte[] BuildHostPeWithNestedResource(string resourceName, byte[] nestedPayload, bool includeLeadingPaddingResource)
    {
        // Build CLR #Strings heap: \0 + resourceName + \0 (plus dummy resource name if padded)
        MemoryStream strings = new MemoryStream();
        strings.WriteByte(0);
        int dummyNameIdx = 0;
        if (includeLeadingPaddingResource)
        {
            dummyNameIdx = (int)strings.Position;
            byte[] dn = Encoding.UTF8.GetBytes("Locara.DummyPad.txt");
            strings.Write(dn, 0, dn.Length);
            strings.WriteByte(0);
        }
        int targetNameIdx = (int)strings.Position;
        byte[] tn = Encoding.UTF8.GetBytes(resourceName);
        strings.Write(tn, 0, tn.Length);
        strings.WriteByte(0);
        while ((strings.Length % 4) != 0) strings.WriteByte(0);
        byte[] stringsBytes = strings.ToArray();

        // Build Resources section (with 8-byte alignment padding after dummy resource just like Roslyn)
        MemoryStream res = new MemoryStream();
        BinaryWriter rw = new BinaryWriter(res);
        uint targetOffset = 0;
        if (includeLeadingPaddingResource)
        {
            byte[] dummy = Encoding.ASCII.GetBytes("pad"); // 4 + 3 = 7 bytes -> pad to 8!
            rw.Write((uint)dummy.Length);
            rw.Write(dummy);
            while ((res.Length % 8) != 0) rw.Write((byte)0);
            // Also add an extra 4-byte zero alignment gap (matching Roslyn 8-byte boundary)
            targetOffset = (uint)res.Position;
        }
        rw.Write((uint)nestedPayload.Length);
        rw.Write(nestedPayload);
        while ((res.Length % 4) != 0) rw.Write((byte)0);
        byte[] resBytes = res.ToArray();

        // Build #~ stream with ManifestResource table (0x28) only.
        MemoryStream tables = new MemoryStream();
        BinaryWriter tw = new BinaryWriter(tables);
        tw.Write((uint)0);
        tw.Write((byte)2);
        tw.Write((byte)0);
        tw.Write((byte)0); // 2-byte heap indices
        tw.Write((byte)1);
        tw.Write((ulong)(1UL << 0x28));
        tw.Write((ulong)0);
        int rowCount = includeLeadingPaddingResource ? 2 : 1;
        tw.Write(rowCount);
        if (includeLeadingPaddingResource)
        {
            tw.Write((uint)0); // Offset
            tw.Write((uint)1); // Flags = Public
            tw.Write((ushort)dummyNameIdx); // Name
            tw.Write((ushort)0); // Implementation (0 = embedded)
        }
        tw.Write(targetOffset);
        tw.Write((uint)1);
        tw.Write((ushort)targetNameIdx);
        tw.Write((ushort)0);
        while ((tables.Length % 4) != 0) tables.WriteByte(0);
        byte[] tablesBytes = tables.ToArray();

        // Build BSJB CLR metadata root
        byte[] ver = Encoding.ASCII.GetBytes("v4.0.30319\0\0"); // 12 bytes
        int mdHeaderSize = 16 + ver.Length + 4 + (8 + 4) + (8 + 12); // 56 bytes
        int tOff = mdHeaderSize;
        int sOff = tOff + tablesBytes.Length;
        MemoryStream md = new MemoryStream();
        BinaryWriter mw = new BinaryWriter(md);
        mw.Write((uint)0x424A5342);
        mw.Write((ushort)1);
        mw.Write((ushort)1);
        mw.Write((uint)0);
        mw.Write(ver.Length);
        mw.Write(ver);
        mw.Write((ushort)0);
        mw.Write((ushort)2);
        mw.Write(tOff);
        mw.Write(tablesBytes.Length);
        mw.Write(Encoding.ASCII.GetBytes("#~\0\0"));
        mw.Write(sOff);
        mw.Write(stringsBytes.Length);
        mw.Write(Encoding.ASCII.GetBytes("#Strings\0\0\0\0"));
        mw.Write(tablesBytes);
        mw.Write(stringsBytes);
        byte[] mdBytes = md.ToArray();

        // Section layout at RVA 0x2000:
        // +0: COR20 header (72 bytes)
        // +72: Metadata (mdBytes)
        // +72+mdBytes.Length: Resources (resBytes)
        uint mdRva = 0x2000 + 72;
        uint resRva = mdRva + (uint)mdBytes.Length;
        MemoryStream sec = new MemoryStream();
        BinaryWriter sw = new BinaryWriter(sec);
        sw.Write((uint)72); // cb
        sw.Write((ushort)2);
        sw.Write((ushort)5);
        sw.Write(mdRva);
        sw.Write((uint)mdBytes.Length);
        sw.Write((uint)1); // Flags = ILONLY
        sw.Write((uint)0); // EntryPointToken
        sw.Write(resRva);
        sw.Write((uint)resBytes.Length);
        sw.Write(new byte[40]); // remaining COR20 fields
        sw.Write(mdBytes);
        sw.Write(resBytes);

        return WrapSingleSectionPe(sec.ToArray(), 0, 0, 0x2000, 72);
    }

    public static byte[] BuildHostPeWithClrMetadataVariant(string variant)
    {
        byte[] stringsBytes = new byte[] { 0, (byte)'a', 0, 0 };
        byte[] resBytes = new byte[16];
        byte[] mdBytes;

        if (variant == "bad-magic")
        {
            mdBytes = Encoding.ASCII.GetBytes("NOT-BSJB-CORRUPT-CLR-METADATA-PAYLOAD");
        }
        else
        {
            MemoryStream tables = new MemoryStream();
            BinaryWriter tw = new BinaryWriter(tables);
            tw.Write((uint)0);
            tw.Write((byte)2);
            tw.Write((byte)0);
            tw.Write((byte)0);
            tw.Write((byte)1);
            if (variant == "zero-resources")
            {
                tw.Write((ulong)0); // validMask = 0 -> rows[0x28] == 0
                tw.Write((ulong)0);
            }
            else
            {
                // Declare 1 ManifestResource row (0x28) but omit the 12-byte row payload (truncated table)
                tw.Write((ulong)(1UL << 0x28));
                tw.Write((ulong)0);
                tw.Write(1);
            }
            byte[] tablesBytes = tables.ToArray();

            byte[] ver = Encoding.ASCII.GetBytes("v4.0.30319\0\0");
            int mdHeaderSize = 16 + ver.Length + 4 + (8 + 4) + (8 + 12);
            int tOff = mdHeaderSize;
            int sOff = tOff + tablesBytes.Length;
            MemoryStream md = new MemoryStream();
            BinaryWriter mw = new BinaryWriter(md);
            mw.Write((uint)0x424A5342);
            mw.Write((ushort)1);
            mw.Write((ushort)1);
            mw.Write((uint)0);
            mw.Write(ver.Length);
            mw.Write(ver);
            mw.Write((ushort)0);
            mw.Write((ushort)2);
            mw.Write(tOff);
            mw.Write(tablesBytes.Length);
            mw.Write(Encoding.ASCII.GetBytes("#~\0\0"));
            mw.Write(sOff);
            mw.Write(stringsBytes.Length);
            mw.Write(Encoding.ASCII.GetBytes("#Strings\0\0\0\0"));
            mw.Write(tablesBytes);
            mw.Write(stringsBytes);
            mdBytes = md.ToArray();
        }

        uint mdRva = 0x2000 + 72;
        uint resRva = mdRva + (uint)mdBytes.Length;
        MemoryStream sec = new MemoryStream();
        BinaryWriter sw = new BinaryWriter(sec);
        sw.Write((uint)72);
        sw.Write((ushort)2);
        sw.Write((ushort)5);
        sw.Write(mdRva);
        sw.Write((uint)mdBytes.Length);
        sw.Write((uint)1);
        sw.Write((uint)0);
        sw.Write(resRva);
        sw.Write((uint)resBytes.Length);
        sw.Write(new byte[40]);
        sw.Write(mdBytes);
        sw.Write(resBytes);
        return WrapSingleSectionPe(sec.ToArray(), 0, 0, 0x2000, 72);
    }

    public static byte[] BuildSingleFileBundle(string[] entryNames, byte[][] entryPayloads, bool compressEntries)
    {
        // Build minimal host PE whose section contains [Int64 headerOffset][32-byte BundleSignature]
        byte[] hostSection = new byte[64];
        Buffer.BlockCopy(BundleSignature, 0, hostSection, 16, BundleSignature.Length);
        byte[] hostPe = WrapSingleSectionPe(hostSection, 0, 0, 0, 0);
        int headerOffsetPlaceholderPos = 0x200 + 8;

        MemoryStream bundle = new MemoryStream();
        bundle.Write(hostPe, 0, hostPe.Length);

        long[] offsets = new long[entryNames.Length];
        long[] sizes = new long[entryNames.Length];
        long[] compSizes = new long[entryNames.Length];

        for (int i = 0; i < entryNames.Length; i++)
        {
            offsets[i] = bundle.Position;
            sizes[i] = entryPayloads[i].Length;
            if (compressEntries)
            {
                byte[] zlib = CompressZlib(entryPayloads[i]);
                compSizes[i] = zlib.Length;
                bundle.Write(zlib, 0, zlib.Length);
            }
            else
            {
                compSizes[i] = 0;
                bundle.Write(entryPayloads[i], 0, entryPayloads[i].Length);
            }
        }

        long headerOffset = bundle.Position;
        BinaryWriter bw = new BinaryWriter(bundle);
        bw.Write((uint)6); // MajorVersion
        bw.Write((uint)0); // MinorVersion
        bw.Write(entryNames.Length);
        WriteBundleString(bw, "fixture-bundle");
        bw.Write((long)0); // depsJsonOffset
        bw.Write((long)0); // depsJsonSize
        bw.Write((long)0); // runtimeConfigJsonOffset
        bw.Write((long)0); // runtimeConfigJsonSize
        bw.Write((ulong)0); // flags

        for (int i = 0; i < entryNames.Length; i++)
        {
            bw.Write(offsets[i]);
            bw.Write(sizes[i]);
            bw.Write(compSizes[i]);
            bw.Write((byte)1); // FileType = Assembly
            WriteBundleString(bw, entryNames[i]);
        }

        byte[] result = bundle.ToArray();
        Buffer.BlockCopy(BitConverter.GetBytes(headerOffset), 0, result, headerOffsetPlaceholderPos, 8);
        return result;
    }

    private static byte[] WrapSingleSectionPe(byte[] sectionBytes, uint dbgRva, uint dbgSize, uint cliRva, uint cliSize)
    {
        byte[] header = new byte[0x200];
        header[0] = 0x4D; header[1] = 0x5A; // MZ
        Buffer.BlockCopy(BitConverter.GetBytes(0x40), 0, header, 0x3C, 4); // e_lfanew = 0x40
        header[0x40] = 0x50; header[0x41] = 0x45; // PE\0\0
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)0x8664), 0, header, 0x44, 2); // AMD64
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)1), 0, header, 0x46, 2); // 1 section
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)0xF0), 0, header, 0x54, 2); // SizeOfOptionalHeader
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)0x20B), 0, header, 0x58, 2); // PE32+
        Buffer.BlockCopy(BitConverter.GetBytes((uint)16), 0, header, 0xC4, 4); // NumberOfRvaAndSizes
        // DataDirectory[6] = Debug
        Buffer.BlockCopy(BitConverter.GetBytes(dbgRva), 0, header, 0xF8, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(dbgSize), 0, header, 0xFC, 4);
        // DataDirectory[14] = CLR COR20
        Buffer.BlockCopy(BitConverter.GetBytes(cliRva), 0, header, 0x138, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(cliSize), 0, header, 0x13C, 4);
        // Section header #0 at 0x148
        Buffer.BlockCopy(Encoding.ASCII.GetBytes(".text\0\0\0"), 0, header, 0x148, 8);
        Buffer.BlockCopy(BitConverter.GetBytes((uint)sectionBytes.Length), 0, header, 0x150, 4); // VirtualSize
        Buffer.BlockCopy(BitConverter.GetBytes((uint)0x2000), 0, header, 0x154, 4); // VirtualAddress
        Buffer.BlockCopy(BitConverter.GetBytes((uint)sectionBytes.Length), 0, header, 0x158, 4); // SizeOfRawData
        Buffer.BlockCopy(BitConverter.GetBytes((uint)0x200), 0, header, 0x15C, 4); // PointerToRawData

        byte[] pe = new byte[header.Length + sectionBytes.Length];
        Buffer.BlockCopy(header, 0, pe, 0, header.Length);
        Buffer.BlockCopy(sectionBytes, 0, pe, header.Length, sectionBytes.Length);
        return pe;
    }

    private static byte[] CompressDeflate(byte[] data)
    {
        MemoryStream ms = new MemoryStream();
        using (DeflateStream ds = new DeflateStream(ms, CompressionMode.Compress, true))
            ds.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    private static byte[] CompressZlib(byte[] data)
    {
        byte[] raw = CompressDeflate(data);
        byte[] framed = new byte[2 + raw.Length + 4];
        framed[0] = 0x78;
        framed[1] = 0x9C;
        Buffer.BlockCopy(raw, 0, framed, 2, raw.Length);
        return framed;
    }

    private static void WriteCompressedUInt(Stream s, int value)
    {
        if (value <= 0x7F) { s.WriteByte((byte)value); }
        else if (value <= 0x3FFF) { s.WriteByte((byte)(0x80 | (value >> 8))); s.WriteByte((byte)(value & 0xFF)); }
        else
        {
            s.WriteByte((byte)(0xC0 | (value >> 24)));
            s.WriteByte((byte)((value >> 16) & 0xFF));
            s.WriteByte((byte)((value >> 8) & 0xFF));
            s.WriteByte((byte)(value & 0xFF));
        }
    }

    private static void WriteBundleString(BinaryWriter bw, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        int len = utf8.Length;
        while (len >= 0x80) { bw.Write((byte)((len & 0x7F) | 0x80)); len >>= 7; }
        bw.Write((byte)len);
        bw.Write(utf8);
    }
}
'@
}

function Write-Checksum([string]$Newline = [Environment]::NewLine) {
    $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($sidecar, ($digest + '  ' + [IO.Path]::GetFileName($archive) + $Newline), $ascii)
}

function Write-Fixture([string[]]$Names = $entries, [hashtable]$Content = @{}) {
    if ([IO.File]::Exists($archive)) { [IO.File]::Delete($archive) }
    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $Names) {
            if ($Content.ContainsKey($name)) { $bytes = [byte[]]$Content[$name] }
            else { $bytes = $ascii.GetBytes('fixture content') }
            $stream = $zip.CreateEntry($name).Open()
            try { $stream.Write([byte[]]$bytes, 0, $bytes.Length) }
            finally { $stream.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    Write-Checksum
}

function Set-FixtureEntrySize([int]$Size) {
    $bytes = [IO.File]::ReadAllBytes($archive)
    for ($index = 0; $index -lt ($bytes.Length - 28); $index++) {
        if ([BitConverter]::ToUInt32($bytes, $index) -eq 0x02014b50) {
            [Array]::Copy([BitConverter]::GetBytes($Size), 0, $bytes, $index + 24, 4)
            [IO.File]::WriteAllBytes($archive, $bytes)
            Write-Checksum
            return
        }
    }
    throw 'Missing fixture central directory.'
}

function Assert-Accepted {
    $result = @(& $verify -ArchivePath $archive)
    if ($result.Count -ne 0) { throw 'The verifier emitted success pipeline output.' }
}

function Assert-Rejected([string]$Expected, [string]$PrivateValue = '') {
    try { & $verify -ArchivePath $archive }
    catch {
        if (!$_.Exception.Message.Contains($Expected)) {
            throw "Unexpected rejection category for test expecting '$Expected'."
        }
        if ($PrivateValue -and $_.Exception.Message.Contains($PrivateValue)) {
            throw "The verifier's rejection exposed the test value."
        }
        return
    }
    throw "Expected a package rejection containing '$Expected'."
}

[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
    Write-Fixture
    Assert-Accepted
    Write-Checksum -Newline ([string][char]10)
    Assert-Accepted

    $checksum = [IO.File]::ReadAllText($sidecar)
    foreach ($badChecksum in @(
        $checksum.TrimEnd()
        ($checksum + [Environment]::NewLine)
        $checksum.Replace('  ', ' ')
        $checksum.Replace('Locara-', 'locara-')
        ($checksum.Substring(0, 64).ToUpperInvariant() + $checksum.Substring(64))
    )) {
        [IO.File]::WriteAllText($sidecar, $badChecksum, $ascii)
        Assert-Rejected 'checksum format'
    }
    [IO.File]::WriteAllText($sidecar, ('0' * 64) + $checksum.Substring(64), $ascii)
    Assert-Rejected 'SHA-256 mismatch'
    [IO.File]::Delete($sidecar)
    Assert-Rejected 'checksum could not be opened'

    [IO.File]::WriteAllText($archive, 'invalid ZIP', $ascii)
    Write-Checksum
    Assert-Rejected 'Invalid Windows package ZIP'
    Write-Fixture -Names $entries[0..2]
    Assert-Rejected 'package entries'
    Write-Fixture -Names ($entries + 'extra.txt')
    Assert-Rejected 'package entries'
    Write-Fixture -Names ($entries[0..2] + 'docs/Windows-Release.md')
    Assert-Rejected 'package entries'
    Write-Fixture -Names ($entries[0..2] + $entries[0])
    Assert-Rejected 'package entries'
    Write-Fixture -Names ($entries[0..2] + 'windows-release.md')
    Assert-Rejected 'package entries'
    Write-Fixture -Content @{'Windows-Release.md' = [byte[]]::new(0)}
    Assert-Rejected 'expanded size'
    Write-Fixture
    Set-FixtureEntrySize (512MB + 1)
    Assert-Rejected 'expanded size'
    Write-Fixture
    Set-FixtureEntrySize 99
    Assert-Rejected 'entry could not be scanned'
    Write-Fixture
    Set-FixtureEntrySize 1
    Assert-Rejected 'entry could not be scanned'

    $windowsPath = 'Q:\fixture\example\workspace.txt'
    $posixPath = '/' + 'home' + '/fixture/workspace.txt'
    $uncPath = '\\fixture-machine\workspace\private.txt'
    Write-Fixture -Content @{'Locara.Desktop.exe' = $ascii.GetBytes($windowsPath)}
    Assert-Rejected 'absolute machine path' $windowsPath
    Write-Fixture -Content @{'Windows-Release.md' = $ascii.GetBytes($posixPath)}
    Assert-Rejected 'absolute machine path' $posixPath
    Write-Fixture -Content @{'THIRD-PARTY-LICENSES.txt' = $ascii.GetBytes($uncPath)}
    Assert-Rejected 'absolute machine path' $uncPath
    $fakePdb = $ascii.GetBytes('RSDS') + [byte[]]::new(20) + $ascii.GetBytes('Q:\fixture\not-reviewed.pdb') + [byte]0
    Write-Fixture -Content @{'Locara.Desktop.exe' = [byte[]]$fakePdb}
    Assert-Rejected 'absolute machine path'

    $nativeSource = 'Q:\a\_work\1\s\src\runtime\src\coreclr\vm\example.cpp'
    $nativeSourceBytes = [Text.Encoding]::Unicode.GetBytes($nativeSource + [char]0)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $nativeSourceBytes}
    Assert-Accepted
    Write-Fixture -Content @{'LICENSE' = $nativeSourceBytes}
    Assert-Rejected 'absolute machine path'
    $appSource = $nativeSource.Replace('\runtime\', '\unrelated\')
    Write-Fixture -Content @{'Locara.Desktop.exe' = $ascii.GetBytes($appSource + [char]0)}
    Assert-Rejected 'absolute machine path'
    $fakeKey = 'sk-' + ('a' * 32)
    Write-Fixture -Content @{'LICENSE' = $ascii.GetBytes($fakeKey)}
    Assert-Rejected 'credential pattern' $fakeKey

    # Start just before the scanner's first read boundary at an odd byte alignment.
    $crossesRead = [byte[]]::new(69627) + [Text.Encoding]::Unicode.GetBytes($fakeKey)
    Write-Fixture -Content @{'Locara.Desktop.exe' = [byte[]]$crossesRead}
    Assert-Rejected 'credential pattern' $fakeKey
    $widePath = [Text.Encoding]::Unicode.GetBytes($windowsPath)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $widePath}
    Assert-Rejected 'absolute machine path' $windowsPath

    $originalName = $env:USERNAME
    $fakeName = 'locara-fixture-account'
    try {
        $env:USERNAME = $fakeName
        Write-Fixture -Content @{'Locara.Desktop.exe' = $ascii.GetBytes('account=' + $fakeName)}
        Assert-Rejected 'local identity' $fakeName
        Write-Fixture -Content @{'Locara.Desktop.exe' = $ascii.GetBytes('prefix-' + $fakeName + '-suffix')}
        Assert-Accepted
    }
    finally { $env:USERNAME = $originalName }

    # --- Deep binary inspection regression tests (MPDB, nested ManifestResource, Single-File Bundle) ---
    $synthWin = 'Q:\fixture-synth\src\UnityRtlFixPlugin.cs'
    $synthPosix = '/' + 'home' + '/fixture-synth/src/UnityRtlFixPlugin.cs'
    $synthUnc = '\\fixture-synth\share\UnityRtlFixPlugin.cs'
    $cleanMapped = '/_/src/Locara.UnityRtlFix/UnityRtlFixPlugin.cs'

    # 1. Standalone PE MPDB with #Blob-segmented Windows, POSIX, and UNC paths (not verbatim in decompressed PDB)
    $winPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@($synthWin), $null)
    if ([Text.Encoding]::GetEncoding(28591).GetString($winPdb).Contains($synthWin)) {
        throw 'Synthetic Portable PDB fixture must segment Document paths across #Blob entries.'
    }
    $winPluginPe = [LocaraPackageFixtureBuilder]::BuildPeWithMpdb($winPdb, $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $winPluginPe}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthWin

    $posixPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@($synthPosix), $null)
    Write-Fixture -Content @{'Locara.Desktop.exe' = ([LocaraPackageFixtureBuilder]::BuildPeWithMpdb($posixPdb, $false))}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthPosix

    $uncPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@($synthUnc), $null)
    Write-Fixture -Content @{'Locara.Desktop.exe' = ([LocaraPackageFixtureBuilder]::BuildPeWithMpdb($uncPdb, $false))}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthUnc

    # 2. Nested PE inside COR20 ManifestResource (with Roslyn 8-byte alignment padding before the nested PE)
    $hostCorePe = [LocaraPackageFixtureBuilder]::BuildHostPeWithNestedResource('Locara.UnityRtlFix.dll', $winPluginPe, $true)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $hostCorePe}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthWin

    # 3. .NET v6 Single-File Bundle wrapping Locara.Core.dll -> Locara.UnityRtlFix.dll (uncompressed AND Zlib-compressed)
    $uncompBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Locara.Core.dll'), [byte[][]]@(,$hostCorePe), $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $uncompBundle}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthWin

    $compBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Locara.Core.dll'), [byte[][]]@(,$hostCorePe), $true)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $compBundle}
    Assert-Rejected 'absolute machine path in embedded debug symbols' $synthWin

    # Compressed bundle entry containing a plain synthetic path outside MPDB must also be caught.
    $plainCompBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('notes.txt'), [byte[][]]@(,$ascii.GetBytes($synthWin)), $true)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $plainCompBundle}
    Assert-Rejected 'absolute machine path' $synthWin

    # 4. SourceLink JSON, credential pattern, and $env:USERNAME inside MPDB (even with 0 Document rows)
    $sourceLinkJson = '{"documents":{"Q:\\fixture-synth\\*":"https://example.invalid/repo/*"}}'
    $sourceLinkPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@(), $sourceLinkJson)
    Write-Fixture -Content @{'Locara.Desktop.exe' = ([LocaraPackageFixtureBuilder]::BuildPeWithMpdb($sourceLinkPdb, $false))}
    Assert-Rejected 'absolute machine path in embedded debug symbols' 'fixture-synth'

    $secretInPdb = 'sk-' + ('b' * 32)
    $credPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@(), $secretInPdb)
    Write-Fixture -Content @{'Locara.Desktop.exe' = ([LocaraPackageFixtureBuilder]::BuildPeWithMpdb($credPdb, $false))}
    Assert-Rejected 'credential pattern in embedded debug symbols' $secretInPdb

    try {
        $env:USERNAME = $fakeName
        $userPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@(), ('owner=' + $fakeName))
        Write-Fixture -Content @{'Locara.Desktop.exe' = ([LocaraPackageFixtureBuilder]::BuildPeWithMpdb($userPdb, $false))}
        Assert-Rejected 'local identity or workspace path in embedded debug symbols' $fakeName
    }
    finally { $env:USERNAME = $originalName }

    # 5. Clean deterministic/mapped MPDB path (/_/) accepted both standalone and nested inside bundle
    $cleanPdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@($cleanMapped), $null)
    $cleanPluginPe = [LocaraPackageFixtureBuilder]::BuildPeWithMpdb($cleanPdb, $false)
    $cleanHostPe = [LocaraPackageFixtureBuilder]::BuildHostPeWithNestedResource('Locara.UnityRtlFix.dll', $cleanPluginPe, $true)
    $cleanBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Locara.Core.dll'), [byte[][]]@(,$cleanHostPe), $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $cleanPluginPe}
    Assert-Accepted
    Write-Fixture -Content @{'Locara.Desktop.exe' = $cleanBundle}
    Assert-Accepted

    # Verify both the clean standalone app and a private path hidden inside its debug symbols.
    foreach ($assembly in @($cleanPluginPe, $winPluginPe)) {
        $player = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Arabic-Setup.dll'), [byte[][]]@(,$assembly), $false)
        $desktop = [LocaraPackageFixtureBuilder]::BuildHostPeWithNestedResource('Locara.PlayerSetup', $player, $true)
        $outer = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Locara.Desktop.dll'), [byte[][]]@(,$desktop), $false)
        Write-Fixture -Content @{'Locara.Desktop.exe' = $outer}
        if ([object]::ReferenceEquals($assembly, $cleanPluginPe)) { Assert-Accepted }
        else { Assert-Rejected 'absolute machine path in embedded debug symbols in player setup' $synthWin }
    }

    # 6. RBush.dll allowlist boundary: wrong PDB hash at depth 0 rejected; spoofed nested RBush.dll at depth 1 rejected
    $rbushFakePdb = [LocaraPackageFixtureBuilder]::BuildPortablePdb([string[]]@('Q:\fixture-rbush\RBush.cs'), $null)
    $rbushFakePe = [LocaraPackageFixtureBuilder]::BuildPeWithMpdb($rbushFakePdb, $false)
    $rbushTopBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('RBush.dll'), [byte[][]]@(,$rbushFakePe), $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $rbushTopBundle}
    Assert-Rejected 'absolute machine path in embedded debug symbols' 'fixture-rbush'

    $nestedRbushHost = [LocaraPackageFixtureBuilder]::BuildHostPeWithNestedResource('RBush.dll', $rbushFakePe, $false)
    $nestedRbushBundle = [LocaraPackageFixtureBuilder]::BuildSingleFileBundle([string[]]@('Locara.Core.dll'), [byte[][]]@(,$nestedRbushHost), $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $nestedRbushBundle}
    Assert-Rejected 'absolute machine path in embedded debug symbols' 'fixture-rbush'

    # 7. Corrupt/truncated MPDB Deflate stream and invalid non-BSJB MPDB payload fail closed
    $corruptDeflatePe = [LocaraPackageFixtureBuilder]::BuildPeWithMpdb($winPdb, $true)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $corruptDeflatePe}
    Assert-Rejected 'entry could not be scanned'

    $nonBsjbPe = [LocaraPackageFixtureBuilder]::BuildPeWithMpdb($ascii.GetBytes('NOT-A-VALID-BSJB-PORTABLE-PDB-PAYLOAD'), $false)
    Write-Fixture -Content @{'Locara.Desktop.exe' = $nonBsjbPe}
    Assert-Rejected 'entry could not be scanned'

    # 8. Truncated/corrupt CLR metadata in PE with resources fails closed (InvalidDataException), while valid 0-resource metadata passes
    $badClrMagicPe = [LocaraPackageFixtureBuilder]::BuildHostPeWithClrMetadataVariant('bad-magic')
    Write-Fixture -Content @{'Locara.Desktop.exe' = $badClrMagicPe}
    Assert-Rejected 'entry could not be scanned'

    $truncatedClrTablePe = [LocaraPackageFixtureBuilder]::BuildHostPeWithClrMetadataVariant('truncated-table')
    Write-Fixture -Content @{'Locara.Desktop.exe' = $truncatedClrTablePe}
    Assert-Rejected 'entry could not be scanned'

    $zeroResourceClrPe = [LocaraPackageFixtureBuilder]::BuildHostPeWithClrMetadataVariant('zero-resources')
    Write-Fixture -Content @{'Locara.Desktop.exe' = $zeroResourceClrPe}
    Assert-Accepted

    # 9. Windows-Release.md version guard rejects stale versions and enforces ExpectedVersion when requested
    $propsPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'Directory.Build.props'
    $repoVersion = ([xml](Get-Content -LiteralPath $propsPath -Raw)).Project.PropertyGroup.Version.InnerText
    $versionWord = ([string][char]0x0646 + [char]0x0633 + [char]0x062E + [char]0x0629)

    $staleDoc = [Text.Encoding]::UTF8.GetBytes("# Guide`n$versionWord 1.9.0`n")
    Write-Fixture -Content @{'Windows-Release.md' = $staleDoc}
    Assert-Rejected 'stale version'

    $currentDoc = [Text.Encoding]::UTF8.GetBytes("# Guide`n$versionWord $repoVersion`n")
    Write-Fixture -Content @{'Windows-Release.md' = $currentDoc}
    $withExpected = @(& $verify -ArchivePath $archive -ExpectedVersion $repoVersion)
    if ($withExpected.Count -ne 0) { throw 'The verifier emitted output when ExpectedVersion matched.' }

    $missingVersionDoc = [Text.Encoding]::UTF8.GetBytes("# Guide without release number`n")
    Write-Fixture -Content @{'Windows-Release.md' = $missingVersionDoc}
    $missingRejected = $false
    try { & $verify -ArchivePath $archive -ExpectedVersion $repoVersion }
    catch {
        if ($_.Exception.Message.Contains('missing expected release version')) { $missingRejected = $true }
        else { throw "Unexpected error when Windows-Release.md omitted ExpectedVersion: $($_.Exception.Message)" }
    }
    if (!$missingRejected) { throw 'Expected rejection when Windows-Release.md omits ExpectedVersion.' }

    Write-Host 'Windows package verifier tests passed.'
}
finally {
    [IO.File]::Delete($archive)
    [IO.File]::Delete($sidecar)
    [IO.Directory]::Delete($fixture)
}

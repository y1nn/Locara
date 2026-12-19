using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class EmbeddedPluginPrivacyTests
{
    private static readonly Regex AbsolutePathPattern = new(
        @"(?<![A-Za-z0-9_])[A-Za-z]:[\\/](?![\\/])(?:[A-Za-z0-9_.#+() -]{1,254}[\\/][A-Za-z0-9_.#+()-]{2}|[A-Za-z0-9_.#+() -]{2,254}(?=[\x00\r\n""']|\z))|" +
        @"\\\\(?:\?\\UNC\\)?[A-Za-z0-9_.-]{2,}\\[A-Za-z0-9_.-]{2,}|" +
        @"(?<![A-Za-z0-9_.:/\\-])(?:file://)?/(?:ho" + @"me|Us" + @"ers|mnt/[A-Za-z]|root|Volumes|workspace|workspaces|projects|builds|tmp)/[^/\s\x00]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    [Fact]
    public void EmbeddedUnityPluginContainsNoLocalPaths()
    {
        byte[] pluginBytes = UnityClassicRtlPlugin.LoadPluginBytes();
        Assert.True(pluginBytes.Length > 4096);

        string corePath = typeof(UnityClassicRtlPlugin).Assembly.Location;
        Assert.True(File.Exists(corePath));

        byte[]? extractedFromCore = TryExtractManifestResource(File.ReadAllBytes(corePath), "Locara.UnityRtlFix.dll");
        Assert.NotNull(extractedFromCore);
        Assert.Equal(pluginBytes, extractedFromCore);

#if DEBUG
        bool requireNoEmbeddedPdb = false;
#else
        bool requireNoEmbeddedPdb = true;
#endif

        List<string> findings = InspectPeRecursive(pluginBytes, "Locara.UnityRtlFix.dll", requireNoEmbeddedPdb);
        Assert.Empty(findings);

        // Ensure stripping symbols preserved valid plugin metadata.
        using var pe = new PEReader(ImmutableArray.Create(pluginBytes));
        MetadataReader md = pe.GetMetadataReader();
        Assert.Equal("Locara.UnityRtlFix", md.GetString(md.GetAssemblyDefinition().Name));
    }

    [Fact]
    public void MetadataPrivacyInspectorDetectsSyntheticLeaksInPluginAndNestedResource()
    {
        string synthWindows = @"Q:\synthetic-workspace\src\FakeUnityPlugin.cs";
        string synthPosix = "/" + "home" + "/synthetic-dev/src/FakeUnityPlugin.cs";
        string synthSourceLink = "{\"documents\":{\"Q:\\\\synthetic-workspace\\\\*\":\"https://example.invalid/repo/*\"}}";
        string cleanMapped = "/_/src/FakeUnityPlugin.cs";

        byte[] leakyWindowsPlugin = BuildSyntheticPeWithEmbeddedPdb([synthWindows]);
        Assert.NotEmpty(InspectPeRecursive(leakyWindowsPlugin, "FakeUnityPlugin.dll", requireNoEmbeddedPdb: false));

        byte[] leakyPosixPlugin = BuildSyntheticPeWithEmbeddedPdb([synthPosix]);
        Assert.NotEmpty(InspectPeRecursive(leakyPosixPlugin, "FakeUnityPlugin.dll", requireNoEmbeddedPdb: false));

        byte[] leakySourceLinkPlugin = BuildSyntheticPeWithEmbeddedPdb([], sourceLinkJson: synthSourceLink);
        Assert.NotEmpty(InspectPeRecursive(leakySourceLinkPlugin, "FakeUnityPlugin.dll", requireNoEmbeddedPdb: false));

        byte[] hostWithLeakyPlugin = BuildSyntheticHostPeWithEmbeddedResource("Locara.UnityRtlFix.dll", leakyWindowsPlugin);
        List<string> nestedFindings = InspectPeRecursive(hostWithLeakyPlugin, "FakeCore.dll", requireNoEmbeddedPdb: false);
        Assert.Contains(nestedFindings, f => f.Contains("Locara.UnityRtlFix.dll", StringComparison.Ordinal));

        byte[] cleanMappedPlugin = BuildSyntheticPeWithEmbeddedPdb([cleanMapped]);
        Assert.Empty(InspectPeRecursive(cleanMappedPlugin, "CleanPlugin.dll", requireNoEmbeddedPdb: false));
        Assert.NotEmpty(InspectPeRecursive(cleanMappedPlugin, "CleanPlugin.dll", requireNoEmbeddedPdb: true));

        byte[] hostWithCleanPlugin = BuildSyntheticHostPeWithEmbeddedResource("Locara.UnityRtlFix.dll", cleanMappedPlugin);
        Assert.Empty(InspectPeRecursive(hostWithCleanPlugin, "CleanCore.dll", requireNoEmbeddedPdb: false));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void CleanAndRebuildAfterExistingOutputsProducePathFreeEmbeddedPlugin()
    {
        string repoRoot = FindRepositoryRoot();
        string dotnet = ResolveDotnetExecutable();

        using var ws = new TempWorkspace();
        string isolatedRoot = ws.PathOf("synth-checkout");
        CopyMinimalBuildTree(repoRoot, isolatedRoot);

        string coreProject = Path.Combine(isolatedRoot, "src", "Locara.Core", "Locara.Core.csproj");
        string pluginProject = Path.Combine(isolatedRoot, "src", "Locara.UnityRtlFix", "Locara.UnityRtlFix.csproj");
        string pluginDll = Path.Combine(isolatedRoot, "src", "Locara.UnityRtlFix", "bin", "Release", "netstandard2.0", "Locara.UnityRtlFix.dll");
        string coreDll = Path.Combine(isolatedRoot, "src", "Locara.Core", "bin", "Release", "net10.0", "Locara.Core.dll");

        // 1. Restore once in isolated workspace using locked mode.
        RunDotnet(dotnet, isolatedRoot, "restore", coreProject, "--locked-mode");

        // 2. Clean isolated Release build -> plugin DLL and Core DLL (including nested resource) must be clean and MPDB-free.
        RunDotnet(dotnet, isolatedRoot, "build", coreProject, "-c", "Release", "--no-restore",
            "-p:DebugType=none", "-p:DebugSymbols=false", "-p:TreatWarningsAsErrors=true");

        Assert.True(File.Exists(pluginDll));
        Assert.True(File.Exists(coreDll));
        byte[] cleanPluginBytes = File.ReadAllBytes(pluginDll);
        byte[] cleanCoreBytes = File.ReadAllBytes(coreDll);

        Assert.Empty(InspectPeRecursive(cleanPluginBytes, "Locara.UnityRtlFix.dll", requireNoEmbeddedPdb: true));
        Assert.Empty(InspectPeRecursive(cleanCoreBytes, "Locara.Core.dll", requireNoEmbeddedPdb: true));
        Assert.Equal(cleanPluginBytes, TryExtractManifestResource(cleanCoreBytes, "Locara.UnityRtlFix.dll"));

        // 3. Pre-seed dirty existing output with embedded PDB and unmapped source paths (simulating prior dirty build).
        RunDotnet(dotnet, isolatedRoot, "build", pluginProject, "-c", "Release", "--no-restore",
            "-p:DebugType=embedded", "-p:DebugSymbols=true", "-p:PathMap=");

        byte[] dirtyPluginBytes = File.ReadAllBytes(pluginDll);
        List<string> dirtyFindings = InspectPeRecursive(dirtyPluginBytes, "Locara.UnityRtlFix.dll", requireNoEmbeddedPdb: false);
        Assert.NotEmpty(dirtyFindings);

        // 4. Rebuild Core in Release WITHOUT cleaning existing outputs -> stale dirty plugin must be invalidated and stripped.
        RunDotnet(dotnet, isolatedRoot, "build", coreProject, "-c", "Release", "--no-restore",
            "-p:DebugType=none", "-p:DebugSymbols=false", "-p:TreatWarningsAsErrors=true");

        byte[] rebuiltPluginBytes = File.ReadAllBytes(pluginDll);
        byte[] rebuiltCoreBytes = File.ReadAllBytes(coreDll);

        Assert.Empty(InspectPeRecursive(rebuiltPluginBytes, "Locara.UnityRtlFix.dll", requireNoEmbeddedPdb: true));
        Assert.Empty(InspectPeRecursive(rebuiltCoreBytes, "Locara.Core.dll", requireNoEmbeddedPdb: true));
        Assert.Equal(rebuiltPluginBytes, TryExtractManifestResource(rebuiltCoreBytes, "Locara.UnityRtlFix.dll"));
    }

    private static List<string> InspectPeRecursive(byte[] peBytes, string label, bool requireNoEmbeddedPdb, int depth = 0)
    {
        var findings = new List<string>();
        if (depth > 4)
        {
            findings.Add($"{label}: excessive nested PE recursion depth");
            return findings;
        }

        // Raw byte scans (ISO-8859-1 + UTF-16LE both alignments)
        string latin1 = Encoding.Latin1.GetString(peBytes);
        if (AbsolutePathPattern.IsMatch(latin1))
            findings.Add($"{label}: raw ASCII/UTF-8 absolute path");
        for (int offset = 0; offset <= 1; offset++)
        {
            int charLen = (peBytes.Length - offset) / 2;
            if (charLen <= 0) continue;
            string wide = Encoding.Unicode.GetString(peBytes, offset, charLen * 2);
            if (AbsolutePathPattern.IsMatch(wide))
                findings.Add($"{label}: raw UTF-16LE absolute path");
        }

        using var pe = new PEReader(ImmutableArray.Create(peBytes));
        foreach (DebugDirectoryEntry entry in pe.ReadDebugDirectory())
        {
            if (entry.Type == DebugDirectoryEntryType.CodeView)
            {
                CodeViewDebugDirectoryData cv = pe.ReadCodeViewDebugDirectoryData(entry);
                if (AbsolutePathPattern.IsMatch(cv.Path))
                    findings.Add($"{label}: CodeView absolute path");
            }
            else if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
            {
                if (requireNoEmbeddedPdb)
                    findings.Add($"{label}: unexpected EmbeddedPortablePdb");

                using MetadataReaderProvider pdbProvider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                MetadataReader pdb = pdbProvider.GetMetadataReader();
                foreach (DocumentHandle docHandle in pdb.Documents)
                {
                    Document doc = pdb.GetDocument(docHandle);
                    string docName = pdb.GetString(doc.Name);
                    if (AbsolutePathPattern.IsMatch(docName))
                        findings.Add($"{label}: EmbeddedPortablePdb Document absolute path");
                }
                foreach (CustomDebugInformationHandle cdiHandle in pdb.CustomDebugInformation)
                {
                    CustomDebugInformation cdi = pdb.GetCustomDebugInformation(cdiHandle);
                    byte[] valueBytes = pdb.GetBlobBytes(cdi.Value);
                    string text = Encoding.UTF8.GetString(valueBytes);
                    string unescaped = text.Replace("\\\\", "\\").Replace("\\/", "/").Replace("\\*\"", "\"").Replace("/*\"", "\"");
                    if (AbsolutePathPattern.IsMatch(text) || AbsolutePathPattern.IsMatch(unescaped))
                        findings.Add($"{label}: EmbeddedPortablePdb CustomDebugInformation absolute path");
                }
            }
        }

        if (pe.HasMetadata && pe.PEHeaders.CorHeader is { ResourcesDirectory.Size: > 0 } corHeader)
        {
            MetadataReader md = pe.GetMetadataReader();
            PEMemoryBlock resSection = pe.GetSectionData(corHeader.ResourcesDirectory.RelativeVirtualAddress);
            foreach (ManifestResourceHandle resHandle in md.ManifestResources)
            {
                ManifestResource res = md.GetManifestResource(resHandle);
                if (!res.Implementation.IsNil) continue;
                string name = md.GetString(res.Name);
                if (AbsolutePathPattern.IsMatch(name))
                    findings.Add($"{label}: ManifestResource name absolute path");

                byte[]? payload = ReadResourcePayload(resSection, (int)res.Offset);
                if (payload != null && payload.Length > 0x40 && payload[0] == (byte)'M' && payload[1] == (byte)'Z')
                    findings.AddRange(InspectPeRecursive(payload, $"{label}::{name}", requireNoEmbeddedPdb, depth + 1));
            }
        }

        return findings;
    }

    private static byte[]? TryExtractManifestResource(byte[] peBytes, string resourceName)
    {
        using var pe = new PEReader(ImmutableArray.Create(peBytes));
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { ResourcesDirectory.Size: > 0 } corHeader)
            return null;
        MetadataReader md = pe.GetMetadataReader();
        PEMemoryBlock resSection = pe.GetSectionData(corHeader.ResourcesDirectory.RelativeVirtualAddress);
        foreach (ManifestResourceHandle resHandle in md.ManifestResources)
        {
            ManifestResource res = md.GetManifestResource(resHandle);
            if (!res.Implementation.IsNil) continue;
            if (string.Equals(md.GetString(res.Name), resourceName, StringComparison.Ordinal))
                return ReadResourcePayload(resSection, (int)res.Offset);
        }
        return null;
    }

    private static byte[]? ReadResourcePayload(PEMemoryBlock resSection, int offset)
    {
        if (offset < 0 || offset + 4 > resSection.Length) return null;
        BlobReader reader = resSection.GetReader(offset, resSection.Length - offset);
        int length = reader.ReadInt32();
        if (length < 0 || length > reader.RemainingBytes) return null;
        return reader.ReadBytes(length);
    }

    private static byte[] BuildSyntheticPeWithEmbeddedPdb(string[] documentPaths, string? sourceLinkJson = null)
    {
        var asmMd = new MetadataBuilder();
        asmMd.AddModule(0, asmMd.GetOrAddString("FakePlugin.dll"), asmMd.GetOrAddGuid(Guid.NewGuid()), default, default);
        asmMd.AddAssembly(asmMd.GetOrAddString("FakePlugin"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        asmMd.AddTypeDefinition(default, default, asmMd.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        var pdbMd = new MetadataBuilder();
        foreach (string docPath in documentPaths)
        {
            pdbMd.AddDocument(
                name: pdbMd.GetOrAddDocumentName(docPath),
                hashAlgorithm: default,
                hash: default,
                language: pdbMd.GetOrAddGuid(new Guid("3f5162f8-07c6-11d3-9053-00c04fa302a1")));
        }
        if (sourceLinkJson != null)
        {
            pdbMd.AddCustomDebugInformation(
                parent: EntityHandle.ModuleDefinition,
                kind: pdbMd.GetOrAddGuid(new Guid("cc110556-a091-4d38-9fec-25ab9a351a6a")),
                value: pdbMd.GetOrAddBlobUTF8(sourceLinkJson));
        }

        var pdbBlob = new BlobBuilder();
        var pdbBuilder = new PortablePdbBuilder(pdbMd, asmMd.GetRowCounts(), default);
        BlobContentId pdbContentId = pdbBuilder.Serialize(pdbBlob);

        var debugDir = new DebugDirectoryBuilder();
        debugDir.AddCodeViewEntry("FakePlugin.pdb", pdbContentId, 0x0100);
        debugDir.AddEmbeddedPortablePdbEntry(pdbBlob, 0x0100);

        var peBuilder = new ManagedPEBuilder(
            header: PEHeaderBuilder.CreateLibraryHeader(),
            metadataRootBuilder: new MetadataRootBuilder(asmMd),
            ilStream: new BlobBuilder(),
            debugDirectoryBuilder: debugDir);

        var peBlob = new BlobBuilder();
        peBuilder.Serialize(peBlob);
        return peBlob.ToArray();
    }

    private static byte[] BuildSyntheticHostPeWithEmbeddedResource(string resourceName, byte[] resourcePayload)
    {
        var asmMd = new MetadataBuilder();
        asmMd.AddModule(0, asmMd.GetOrAddString("FakeCore.dll"), asmMd.GetOrAddGuid(Guid.NewGuid()), default, default);
        asmMd.AddAssembly(asmMd.GetOrAddString("FakeCore"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        asmMd.AddTypeDefinition(default, default, asmMd.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        var managedResources = new BlobBuilder();
        int offset = managedResources.Count;
        managedResources.WriteInt32(resourcePayload.Length);
        managedResources.WriteBytes(resourcePayload);

        asmMd.AddManifestResource(
            attributes: ManifestResourceAttributes.Public,
            name: asmMd.GetOrAddString(resourceName),
            implementation: default,
            offset: (uint)offset);

        var peBuilder = new ManagedPEBuilder(
            header: PEHeaderBuilder.CreateLibraryHeader(),
            metadataRootBuilder: new MetadataRootBuilder(asmMd),
            ilStream: new BlobBuilder(),
            managedResources: managedResources);

        var peBlob = new BlobBuilder();
        peBuilder.Serialize(peBlob);
        return peBlob.ToArray();
    }

    private static string FindRepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Locara.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new InvalidOperationException("Could not locate Locara.slnx from test base directory.");
    }

    private static string ResolveDotnetExecutable()
    {
        string? hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
            return hostPath;
        string? procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath) &&
            Path.GetFileNameWithoutExtension(procPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(procPath))
            return procPath;
        return "dotnet";
    }

    private static void CopyMinimalBuildTree(string sourceRoot, string destRoot)
    {
        Directory.CreateDirectory(destRoot);
        foreach (string rootFile in new[] { "global.json", "Directory.Build.props", "Directory.Build.targets", "NuGet.Config" })
        {
            string src = Path.Combine(sourceRoot, rootFile);
            if (File.Exists(src))
                File.Copy(src, Path.Combine(destRoot, rootFile), overwrite: true);
        }

        CopyDirectoryFiltered(
            Path.Combine(sourceRoot, "src", "Locara.UnityRtlFix"),
            Path.Combine(destRoot, "src", "Locara.UnityRtlFix"));
        CopyDirectoryFiltered(
            Path.Combine(sourceRoot, "src", "Locara.Core"),
            Path.Combine(destRoot, "src", "Locara.Core"));
    }

    private static void CopyDirectoryFiltered(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(sourceDir))
        {
            string name = Path.GetFileName(sub);
            if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectoryFiltered(sub, Path.Combine(destDir, name));
        }
    }

    private static void RunDotnet(string dotnetExe, string workingDirectory, params string[] arguments)
    {
        var psi = new ProcessStartInfo(dotnetExe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (string arg in arguments)
            psi.ArgumentList.Add(arg);

        psi.ArgumentList.Add("--disable-build-servers");
        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            Task.WhenAll(process.WaitForExitAsync(timeout.Token), stdoutTask, stderrTask)
                .WaitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw new TimeoutException("Timed out waiting for isolated dotnet build or redirected streams.");
        }
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0,
            $"dotnet {string.Join(' ', arguments)} failed with exit {process.ExitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
    }
}

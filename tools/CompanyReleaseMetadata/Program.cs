using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using UeDtLauncher;

if (args is ["sidecar", var zip, var output, var platform, var releaseVersion, var general, var developer])
{
    var metadata = new ReleaseSidecar
    {
        ProjectId = "ue-dt-launcher",
        DisplayName = "UE-DT Launcher",
        Version = releaseVersion,
        Platform = platform,
        EntryPoint = general,
        ExecutablePaths = [developer]
    };
    await SidecarPackageValidator.GenerateAsync(zip, output, metadata);
    await SidecarPackageValidator.ValidateArchiveAsync(zip, metadata);
    return;
}

// Read assembly metadata without loading the target or running a Linux apphost.
if (args is not [var kind, var path, var assemblyName, var version] ||
    (kind != "assembly" && kind != "bundle"))
    throw new ArgumentException("Expected assembly|bundle <file> <assembly-name> <informational-version>.");

using var payload = File.OpenRead(path);
using var assembly = kind == "bundle" ? ReadBundleAssembly(payload, assemblyName + ".dll") : payload;
using var pe = new PEReader(assembly);
var readerMetadata = pe.GetMetadataReader();
var definition = readerMetadata.GetAssemblyDefinition();
if (readerMetadata.GetString(definition.Name) != assemblyName)
    throw new InvalidDataException($"Unexpected assembly name in {path}.");

var versions = new List<string>();
foreach (var handle in definition.GetCustomAttributes())
{
    var attribute = readerMetadata.GetCustomAttribute(handle);
    if (attribute.Constructor.Kind != HandleKind.MemberReference)
        continue;
    var constructor = readerMetadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
    if (constructor.Parent.Kind != HandleKind.TypeReference || readerMetadata.GetString(constructor.Name) != ".ctor")
        continue;
    var type = readerMetadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
    if (readerMetadata.GetString(type.Namespace) != "System.Reflection" ||
        readerMetadata.GetString(type.Name) != "AssemblyInformationalVersionAttribute")
        continue;
    var value = readerMetadata.GetBlobReader(attribute.Value);
    if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { } recorded ||
        value.ReadUInt16() != 0 || value.RemainingBytes != 0)
        throw new InvalidDataException($"Invalid assembly version attribute in {path}.");
    versions.Add(recorded);
}
if (versions is not [var actual] || actual != version)
    throw new InvalidDataException($"Assembly version differs in {path}: {string.Join(", ", versions)}.");

static Stream ReadBundleAssembly(FileStream payload, string name)
{
    // .NET 8 apphost bundle marker and version-6 manifest. This build uses uncompressed entries.
    var signature = Convert.FromHexString("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae");
    var header = new byte[(int)Math.Min(payload.Length, 32 * 1024 * 1024)];
    payload.ReadExactly(header);
    int marker = header.AsSpan().IndexOf(signature);
    if (marker < sizeof(long) || header.AsSpan(marker + signature.Length).IndexOf(signature) >= 0)
        throw new InvalidDataException("Missing or duplicate .NET bundle signature.");
    long manifest = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(marker - sizeof(long)));
    if (manifest < marker + signature.Length || manifest >= payload.Length)
        throw new InvalidDataException("Invalid .NET bundle manifest location.");

    payload.Position = manifest;
    using var reader = new BinaryReader(payload, System.Text.Encoding.UTF8, leaveOpen: true);
    if (reader.ReadUInt32() != 6 || reader.ReadUInt32() != 0)
        throw new InvalidDataException("Expected a .NET 8 bundle manifest.");
    int count = reader.ReadInt32();
    if (count is < 1 or > 4096)
        throw new InvalidDataException("Invalid .NET bundle entry count.");
    _ = ReadBundleString(reader, 256);
    payload.Seek(5 * sizeof(long), SeekOrigin.Current); // deps.json, runtimeconfig.json, and flags
    long assemblyOffset = 0;
    int assemblyLength = 0;
    for (int i = 0; i < count; i++)
    {
        long offset = reader.ReadInt64();
        long length = reader.ReadInt64();
        long compressed = reader.ReadInt64();
        byte type = reader.ReadByte();
        string relative = ReadBundleString(reader, 4096);
        if (offset < 0 || offset > manifest || length < 0 || compressed < 0 ||
            (compressed == 0 ? length : compressed) > manifest - offset)
            throw new InvalidDataException("Invalid .NET bundle entry range.");
        if (relative != name)
            continue;
        if (assemblyLength != 0 || type != 1 || compressed != 0 || length is < 1 or > 64 * 1024 * 1024)
            throw new InvalidDataException("Invalid .NET bundle assembly entry.");
        assemblyOffset = offset;
        assemblyLength = (int)length;
    }
    if (assemblyLength == 0)
        throw new InvalidDataException("The application assembly is missing from the .NET bundle.");

    payload.Position = assemblyOffset;
    var data = new byte[assemblyLength];
    payload.ReadExactly(data);
    return new MemoryStream(data, writable: false);
}

static string ReadBundleString(BinaryReader reader, int limit)
{
    int size = reader.Read7BitEncodedInt();
    if (size < 0 || size > limit)
        throw new InvalidDataException("Invalid .NET bundle string length.");
    var bytes = reader.ReadBytes(size);
    if (bytes.Length != size)
        throw new EndOfStreamException();
    return new System.Text.UTF8Encoding(false, true).GetString(bytes);
}

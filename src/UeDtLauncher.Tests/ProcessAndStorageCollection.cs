using Xunit;

namespace UeDtLauncher.Tests;

// Keep host-level console, filesystem and loopback load outside unrelated test collections.
// Tests in this collection still exercise their own concurrent readers, writers and processes.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessAndStorageCollection
{
    internal const string Name = "Console, update and distribution fixtures";
}

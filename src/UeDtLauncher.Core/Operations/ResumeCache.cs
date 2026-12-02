using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record ResumeRecord(int SchemaVersion,string ReleaseId,string ManifestSha256,string Owner,string Session,long BudgetBytes);

/// <summary>Trusted requester partition and installation-wide content quota. Not a trust source.</summary>
internal sealed class ResumeCache
{
    private const int DigestLength = 64;
    private const string PartialSuffix = ".partial";
    private const string VerifiedSuffix = ".verified";
    private const string TemporarySuffix = ".verified.new";
    internal const long DefaultPortableBudget = 4L * 1024 * 1024 * 1024;
    internal static long? EffectiveBudget(LauncherConfig config) =>
        config.Performance.ResumeCacheBytes ?? (config.IsManagedDeployment ? (long?)null : DefaultPortableBudget);
    private readonly string root;
    private long budget;
    private readonly object gate=new();
    private long storedBytes;
    private long reservedBytes;
    private readonly Dictionary<string,long> sizes=new(SafePath.FileSystemComparer);
    private readonly Dictionary<string,long> reservations=new(SafePath.FileSystemComparer);
    private ResumeCache(string root,long budget,Dictionary<string,long> stored)
    {
        this.root = root;
        this.budget = budget;
        foreach (var item in stored) sizes.Add(item.Key, item.Value);
        storedBytes = sizes.Values.Sum();
    }
    internal static string Digest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    internal static ResumeCache? Open(LauncherConfig config,ManifestDocument document)
    {
        var budget=EffectiveBudget(config);
        if(budget is null or <=0 || !document.SignatureVerified || config.SelectedRelease is null)return null;
        if(document.Manifest.Files.Count>0 && document.Manifest.Files.All(file=>file.Size>budget))return null;
        var owner=config.IsManagedDeployment ? config.TrustedOperationOwner : RuntimeIdentities.Current();
        if (owner is null) return null;
        var parent=config.SimpleResumeCacheDirectory ?? Path.Combine(Path.GetDirectoryName(config.StagingDir)!,"resume-cache");
        SafePath.EnsureNoReparsePoints(Path.GetFullPath(config.StateRootDir),parent);
        var stored=new Dictionary<string,long>(SafePath.FileSystemComparer);
        if(Directory.Exists(parent))
        {
            var pending=new Stack<string>();pending.Push(parent);
            while(pending.TryPop(out var directory))
            {
                foreach(var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    SafePath.EnsureNoReparsePoints(Path.GetFullPath(config.StateRootDir),path);
                    if(Directory.Exists(path))pending.Push(path);
                    else if(Path.GetFileName(path)!="resume.json")stored.Add(path,new FileInfo(path).Length);
                    if(stored.Count+pending.Count>config.Security.MaxManifestFiles*4L)return null;
                }
            }
        }
        var digest=Digest(document.Json);
        var selection = config.SelectedRelease.ReleaseId;
        var root = SafePath.ResolveInsideChecked(parent, config.IsManagedDeployment
            ? "v2/" + Digest(owner.Owner + "\0" + owner.Session) + "/" + digest
            : "v3/" + Digest(owner.Owner + "\0" + selection) + "/" + digest);
        var record=SafePath.ResolveInsideChecked(root,"resume.json");
        var expected = config.IsManagedDeployment
            ? new ResumeRecord(2, selection, digest, owner.Owner, owner.Session, budget.Value)
            : new ResumeRecord(3, selection, digest, owner.Owner, "", budget.Value);
        if(File.Exists(record))
        {
            if(new FileInfo(record).Length>65536)return null;
            ResumeRecord? actual;
            try{actual=JsonSerializer.Deserialize<ResumeRecord>(File.ReadAllText(record),JsonFiles.Options);}catch(JsonException){return null;}
            if(actual is null || actual with{BudgetBytes=expected.BudgetBytes}!=expected)return null;
            if(actual.BudgetBytes!=expected.BudgetBytes)RuntimeStatePersistence.Write(record,expected);
        }
        else RuntimeStatePersistence.Write(record,expected);
        var cache=new ResumeCache(root,budget.Value,stored);
        if (stored.Keys.Any(path => path.EndsWith(TemporarySuffix, SafePath.FileSystemComparison)))
        {
            foreach (var file in document.Manifest.Files)
            {
                var path = cache.Temporary(file);
                if (!stored.ContainsKey(path)) continue;
                try { File.Delete(path); cache.Refresh(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        if(cache.AccountedBytes>budget)return null;
        return cache;
    }
    internal string Partial(ManifestFile file)=>SafePath.ResolveInsideChecked(root,Digest(file.Path)+PartialSuffix);
    private string Complete(ManifestFile file)=>SafePath.ResolveInsideChecked(root,Digest(file.Path)+VerifiedSuffix);
    private string Temporary(ManifestFile file) => SafePath.ResolveInsideChecked(root, Digest(file.Path) + TemporarySuffix);
    internal Reservation? ReservePartial(ManifestFile file)=>Reserve(Partial(file),file.Size);
    private Reservation? Reserve(string path,long maximum)
    {
        lock(gate)
        {
            Refresh(path);
            if(reservations.ContainsKey(path))throw new InvalidOperationException("Duplicate cache writer.");
            var added = Math.Max(0, maximum - sizes.GetValueOrDefault(path));
            if (checked(storedBytes + reservedBytes + added) > budget) return null;
            reservations.Add(path, maximum);
            reservedBytes += added;
            return new(this,path);
        }
    }
    private void Refresh(string path)
    {
        var former = sizes.GetValueOrDefault(path);
        var current = 0L;
        if (File.Exists(path)) sizes[path] = current = new FileInfo(path).Length;
        else sizes.Remove(path);
        storedBytes += current - former;
        if (reservations.TryGetValue(path, out var maximum))
            reservedBytes += Math.Max(0, maximum - current) - Math.Max(0, maximum - former);
    }
    internal long AccountedBytes { get { lock (gate) return storedBytes + reservedBytes; } }
    internal void LimitAdditionalBytes(long additional)
    {
        lock (gate) budget = Math.Min(budget, storedBytes + Math.Max(0, additional));
    }
    internal sealed class Reservation(ResumeCache cache,string path):IDisposable
    {
        internal string Path=>path;
        public void Dispose()
        {
            lock (cache.gate)
            {
                if (!cache.reservations.TryGetValue(path, out var maximum)) return;
                try { cache.Refresh(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep the reservation charged as used bytes until a later refresh can inspect the file.
                    var former = cache.sizes.GetValueOrDefault(path);
                    var charged = Math.Max(former, maximum);
                    cache.sizes[path] = charged;
                    cache.storedBytes += charged - former;
                    cache.reservedBytes -= charged - former;
                }
                cache.reservations.Remove(path);
                cache.reservedBytes -= Math.Max(0, maximum - cache.sizes.GetValueOrDefault(path));
            }
        }
    }
    internal async Task<bool> TryCopyAsync(ManifestFile file,string staging,CancellationToken token,Action? placed=null)
    {
        var source=Complete(file);var created=false;
        try
        {
            if(!File.Exists(source))return false;
            if(new FileInfo(source).Length!=file.Size || !await Hashing.Sha256MatchesAsync(source,file.Sha256,token))
            {File.Delete(source);lock(gate)Refresh(source);return false;}
            File.Copy(source,staging,false);created=true;
            placed?.Invoke();
            if(await Hashing.Sha256MatchesAsync(staging,file.Sha256,token))return true;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        if(created && placed is null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
        return false;
    }
    internal async Task StoreAsync(ManifestFile file,string staging,CancellationToken token)
    {
        var target=Complete(file);var temporary=Temporary(file);
        Reservation? reservation;
        try { reservation = Reserve(temporary, file.Size); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        using var reserved = reservation;
        if (reserved is null) return;
        try
        {
            File.Copy(staging,temporary,false);
            if(!await Hashing.Sha256MatchesAsync(temporary,file.Sha256,token))throw new InvalidDataException("Resume copy changed.");
            File.Move(temporary,target,true);
            lock(gate){Refresh(target);Refresh(temporary);}
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        finally{if(File.Exists(temporary))try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }

    internal bool ClearCompleted(string stateRoot, IReadOnlyList<ManifestFile> files)
    {
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetFullPath(stateRoot), root);
            var digests = files.Select(file => Digest(file.Path)).ToHashSet(SafePath.FileSystemComparer);
            var removed = true;
            // Resolve the names present in the cache. The manifest still defines which names may be deleted.
            foreach (var path in Directory.EnumerateFileSystemEntries(root))
            {
                var name = Path.GetFileName(path);
                if (name.Length <= DigestLength ||
                    !digests.TryGetValue(name[..DigestLength], out var digest) ||
                    CacheSuffix(name.AsSpan(DigestLength)) is not { } suffix)
                    continue;
                try { File.Delete(SafePath.ResolveInsideChecked(root, digest + suffix)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { removed = false; }
            }
            if (!removed) return false;

            var record = SafePath.ResolveInsideChecked(root, "resume.json");
            if (Directory.EnumerateFileSystemEntries(root).Any(path => !SafePath.FileSystemComparer.Equals(path, record)))
                return false;
            File.Delete(record);
            Directory.Delete(root);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return false; }
    }

    private static string? CacheSuffix(ReadOnlySpan<char> suffix)
    {
        var comparison = SafePath.FileSystemComparison;
        if (suffix.Equals(PartialSuffix, comparison)) return PartialSuffix;
        if (suffix.Equals(VerifiedSuffix, comparison)) return VerifiedSuffix;
        if (suffix.Equals(TemporarySuffix, comparison)) return TemporarySuffix;
        return null;
    }
}

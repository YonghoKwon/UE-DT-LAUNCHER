using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static Task WriteQueryJsonAsync<T>(string? path, T result) =>
        WriteQueryOutputAsync(path, writer => writer.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options)), json: true);

    private static async Task WriteQueryOutputAsync(string? path, Action<TextWriter> write, bool json = false)
    {
        if (path is null)
        {
            write(json ? MachineStdout() : Console.Out);
            return;
        }

        var fullPath = Path.GetFullPath(path);
        using var buffer = new StringWriter();
        write(buffer);
        try
        {
            await JsonFiles.WriteBytesAsync(fullPath, Encoding.UTF8.GetBytes(buffer.ToString()), overwrite: false);
        }
        catch (IOException) when (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new CliArgumentException("출력 파일이 이미 있습니다. 새 파일 이름을 지정하세요.");
        }
        Console.WriteLine("저장한 파일 " + fullPath);
    }
}

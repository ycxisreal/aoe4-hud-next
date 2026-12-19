using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Aoe4Hud.Core;

public sealed class WorkspaceStore(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter<ReadFormat>(allowIntegerValues: false) },
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // 仅在首次使用时创建默认配置。损坏或无法读取的文件留给用户恢复。
    public Workspace Load()
    {
        try
        {
            var state = JsonSerializer.Deserialize<Workspace>(File.ReadAllBytes(filePath), Options)
                ?? throw new InvalidDataException("配置内容为空。");
            state.Validate();
            return state;
        }
        catch (FileNotFoundException) { return Workspace.Create(); }
        catch (DirectoryNotFoundException) { return Workspace.Create(); }
    }

    // 先写入同目录临时文件，成功后替换，保留上一次正常保存的副本。
    public void Save(Workspace state)
    {
        state.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Options));
            if (File.Exists(filePath)) File.Replace(temp, filePath, filePath + ".bak");
            else File.Move(temp, filePath);
        }
        finally { File.Delete(temp); }
    }
}

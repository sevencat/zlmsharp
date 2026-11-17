using System.Globalization;
using ZlmSharp.Configuration;
using ZlmSharp.Core;

namespace ZlmSharp.Recording;

/// <summary>
/// 录像相关路径解析：
/// <list type="bullet">
/// <item>录像根目录（存盘 + 查看浏览的读取根）：<c>ZLM_RECORD_ROOT</c> &gt; <c>protocol.mp4_save_path</c> &gt; <c>www</c>；</item>
/// <item>HLS 根目录：<c>ZLM_RECORD_ROOT</c> &gt; <c>protocol.hls_save_path</c> &gt; 录像根目录。</item>
/// </list>
/// 相对路径一律按程序目录（<see cref="AppContext.BaseDirectory"/>）解析。
/// </summary>
internal static class RecordPaths
{
    /// <summary>MP4/FLV 录像根目录：<c>ZLM_RECORD_ROOT</c> &gt; <c>protocol.mp4_save_path</c> &gt; <c>www</c>。</summary>
    public static string ResolveRoot(AppOptions options)
    {
        var root = options.Env.RecordRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            root = options.Protocol.Mp4SavePath;
        }

        if (string.IsNullOrWhiteSpace(root))
        {
            root = "www";
        }

        return ToAbsolute(root);
    }

    /// <summary>HLS 输出根目录：<c>ZLM_RECORD_ROOT</c> &gt; <c>protocol.hls_save_path</c> &gt; 录像根目录。</summary>
    public static string ResolveHlsRoot(AppOptions options)
    {
        // 录像根目录被 .env 覆盖时，HLS 也跟着走，避免"一半在 D 盘一半在 www"
        if (!string.IsNullOrWhiteSpace(options.Env.RecordRoot))
        {
            return ToAbsolute(options.Env.RecordRoot);
        }

        return string.IsNullOrWhiteSpace(options.Protocol.HlsSavePath)
            ? ResolveRoot(options)
            : ToAbsolute(options.Protocol.HlsSavePath);
    }

    /// <summary>相对路径按程序目录解析成绝对路径；已是绝对路径则规范化。</summary>
    public static string ToAbsolute(string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path));

    /// <summary>
    /// 绝对路径 → 相对 <paramref name="root"/> 的归一化路径（<c>/</c> 分隔、不含前缀）；
    /// 不在 root 内返回 null，恰好等于 root 返回空串。
    /// </summary>
    public static string? RelativeTo(string root, string? absolutePath)
    {
        if (string.IsNullOrWhiteSpace(absolutePath))
        {
            return null;
        }

        var baseRoot = Path.TrimEndingDirectorySeparator(root);
        var relative = Path.GetRelativePath(baseRoot, Path.GetFullPath(absolutePath));

        if (relative == ".")
        {
            return string.Empty;
        }

        if (relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        return relative.Replace('\\', '/');
    }

    /// <summary>
    /// 绝对路径 → 相对录像根目录（或 HLS 根目录）的归一化路径；两个根都不包含它时返回 null。
    /// </summary>
    public static string? TryGetRelativePath(AppOptions options, string? absolutePath)
    {
        var relative = RelativeTo(ResolveRoot(options), absolutePath);
        if (!string.IsNullOrEmpty(relative))
        {
            return relative;
        }

        relative = RelativeTo(ResolveHlsRoot(options), absolutePath);
        return string.IsNullOrEmpty(relative) ? null : relative;
    }

    /// <summary>生成 <c>{root}/{app}/{stream}/{yyyy-MM-dd}/{HH-mm-ss}-{index}.{ext}</c> 并确保目录存在。</summary>
    public static string BuildPath(string root, StreamKey key, string extension, DateTimeOffset time, int index)
    {
        var directory = Path.Combine(
            root,
            Sanitize(key.App),
            Sanitize(key.Stream),
            time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        Directory.CreateDirectory(directory);

        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{time:HH-mm-ss}-{index:D3}.{extension}");

        return Path.Combine(directory, name);
    }

    /// <summary>HLS 目录：<c>{root}/{app}/{stream}/hls</c>（播放列表与切片都在这）。</summary>
    public static string BuildHlsDirectory(string root, StreamKey key) =>
        Path.Combine(root, Sanitize(key.App), Sanitize(key.Stream), "hls");

    internal static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var characters = value.Trim().ToCharArray();
        for (var index = 0; index < characters.Length; index++)
        {
            if (Array.IndexOf(invalid, characters[index]) >= 0 || characters[index] == '.')
            {
                characters[index] = '_';
            }
        }

        var result = new string(characters).Trim('_');
        return result.Length == 0 ? "stream" : result;
    }
}

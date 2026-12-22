using System.IO;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// 設定・状態ファイルを「書き終えた別ファイルとの置き換え」で保存する。
/// 直接上書きすると、書き込み中の強制終了や電源断で中身が途中まで（または空）になり、
/// 次の起動で設定や控えを丸ごと失う。
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, contents);
            try
            {
                File.Move(temporaryPath, path, overwrite: true);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // ウイルス対策ソフトや同期ソフトが対象を掴んでいると置き換えだけが失敗することがある。
                // 保存できないよりは従来どおりの直接上書きを選ぶ。
                File.WriteAllText(path, contents);
            }
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // 一時ファイルの後始末に失敗しても保存自体は終わっている。
            }
        }
    }

    /// <summary>読めなかったファイルを、次の保存で上書きされる前に退避する。</summary>
    public static string? TryPreserveBroken(string path)
    {
        try
        {
            var brokenPath = $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(path, brokenPath, overwrite: true);
            return brokenPath;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

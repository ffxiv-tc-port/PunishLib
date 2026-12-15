using ECommons.DalamudServices;
using System;
using System.IO;
using System.Text;

namespace PunishLib.Configuration;

// 本檔假設與契約：
// ①LoadOrDefault 永不擲例外：讀壞的共用設定只回預設值，不讓 8 個消費端插件一起載入失敗。
// ②讀壞的原檔先複製成 <檔名>.bad-yyyyMMdd-HHmmss-fff；既有備份永不覆寫（CreateNew），同內容只留一份。
// ③刻意不依賴 ECommons 的同名功能：PunishLib 與 ECommons 的釘選版本才不必互相綁住。
internal static class ConfigFileSafety
{
    private static readonly object BackupLock = new();

    /// <summary>
    /// Reads <paramref name="path"/> with <paramref name="read"/>. A missing file gives <c>new T()</c> silently;
    /// an exception or a null result backs the file up, logs it, and also gives <c>new T()</c>.
    /// </summary>
    internal static T LoadOrDefault<T>(string path, Func<string, T> read) where T : class, new()
    {
        if (!File.Exists(path))
            return new T();
        string reason;
        try
        {
            var value = read(path);
            if (value != null)
                return value;
            reason = "內容是空的或無法辨識";
        }
        catch (Exception e)
        {
            reason = $"讀取失敗（{e.GetType().Name}: {e.Message}）";
        }
        BackupUnreadable(path, reason);
        return new T();
    }

    /// <summary>Returns the backup file name (an existing identical backup counts), or null. Never throws.</summary>
    internal static string BackupUnreadable(string path, string reason, Func<DateTime> now = null)
    {
        var name = Path.GetFileName(path);
        try
        {
            lock (BackupLock)
            {
                var backup = CreateBackup(path, now ?? (() => DateTime.Now), out var reused);
                Log(false, reused
                    ? $"[PunishLib] 共用設定檔 {name} {reason}，這次使用預設值；之後存檔會用預設值整份覆寫原檔。相同內容先前已備份為 {backup}，這次不再另存。"
                    : $"[PunishLib] 共用設定檔 {name} {reason}，這次使用預設值；之後存檔會用預設值整份覆寫原檔。原檔已備份為 {backup}。");
                return Path.GetFileName(backup);
            }
        }
        catch (Exception e)
        {
            Log(true, $"[PunishLib] 共用設定檔 {name} {reason}，這次使用預設值；之後存檔會用預設值整份覆寫原檔。備份原檔失敗（{e.GetType().Name}: {e.Message}）。");
            return null;
        }
    }

    private static string CreateBackup(string path, Func<DateTime> now, out bool reused)
    {
        var original = File.ReadAllBytes(path);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        var name = Path.GetFileName(path);
        foreach (var old in new DirectoryInfo(dir).EnumerateFiles(name + ".bad-*"))
        {
            if (old.Length != original.Length)
                continue;
            try
            {
                if (File.ReadAllBytes(old.FullName).AsSpan().SequenceEqual(original))
                {
                    reused = true;
                    return old.FullName;
                }
            }
            // Another plugin may still be writing that backup; worst case is one more identical copy.
            catch (IOException)
            {
            }
        }
        var stamp = Path.Combine(dir, $"{name}.bad-{now():yyyyMMdd-HHmmss-fff}");
        for (var i = 0; ; i++)
        {
            var candidate = i == 0 ? stamp : $"{stamp}-{i}";
            try
            {
                using var fs = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(original);
                fs.Flush(true);
                reused = false;
                return candidate;
            }
            catch (IOException) when (i < 9 && File.Exists(candidate))
            {
            }
        }
    }

    /// <summary>File.WriteAllText(path, string) 的編碼：無 BOM、遇孤立代理字元擲例外。</summary>
    internal static readonly Encoding Utf8NoBom = new UTF8Encoding(false, true);

    /// <summary>
    /// 與 <c>File.WriteAllText(path, text, encoding)</c> 逐位元組相同（含 BOM），但關檔前 Flush(true)。
    /// 呼叫端寫的是 <c>.new</c>、之後才 File.Move 取代原檔：沒有落盤的話，斷電後改名可能先於資料進磁碟，原檔變成全 NUL。
    /// </summary>
    internal static void WriteAllTextDurably(string path, string text, Encoding encoding)
    {
        var body = encoding.GetBytes(text ?? "");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        fs.Write(encoding.GetPreamble());
        fs.Write(body);
        fs.Flush(true);
    }

    // Svc.Log can be null if a consumer initializes PunishLib before ECommons; logging must not throw either.
    private static void Log(bool warning, string message)
    {
        try
        {
            if (warning)
                Svc.Log.Warning(message);
            else
                Svc.Log.Information(message);
        }
        catch
        {
        }
    }
}

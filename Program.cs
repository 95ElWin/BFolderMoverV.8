using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

class CombinedMonitor
{
    // ================= GLOBAL =================
    static RootConfig config;

    static string abakDebug = @"C:\Abak\debug";
    static string abakBase = @"C:\Abak";
    static string loadsPath = Path.Combine(abakBase, "Loads");
    static string mainClientServerPath = Path.Combine(abakBase, "ClientServer");

    // ================= INPUT CONTROL =================
    static TaskCompletionSource<bool>? inputTcs;
    static readonly object inputLock = new();
    static bool inputListenerStarted = false;

    static void Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("🖥 AZS Combined Monitor başladı...\n");

        config = LoadConfig();

        StartInputListener();

        Task.Run(DebugLoop);
        Task.Run(ClientServerLoop);

        Thread.Sleep(Timeout.Infinite);
    }

    // ================= CONFIG =================
    static RootConfig LoadConfig()
    {
        string json = File.ReadAllText("KassaMap.json");
        return JsonSerializer.Deserialize<RootConfig>(json)!;
    }

    // ================= INPUT =================
    static void StartInputListener()
    {
        if (inputListenerStarted) return;
        inputListenerStarted = true;

        Task.Run(() =>
        {
            while (true)
            {
                string? input = Console.ReadLine()?.Trim().ToLower();
                if (input == "davam et")
                {
                    lock (inputLock)
                        inputTcs?.TrySetResult(true);
                }
            }
        });
    }

    static async Task<bool> WaitForDavamEt(TimeSpan timeout)
    {
        lock (inputLock)
            inputTcs = new TaskCompletionSource<bool>();

        var completed = await Task.WhenAny(inputTcs.Task, Task.Delay(timeout));
        return completed == inputTcs.Task;
    }

    // ================= DEBUG LOOP =================
    static async Task DebugLoop()
    {
        while (true)
        {
            try { await CheckAndProcessDebug(); }
            catch (Exception ex)
            {
                Console.WriteLine("❌ Debug Xəta: " + ex.Message);
            }
            await Task.Delay(60000);
        }
    }

    static async Task CheckAndProcessDebug()
    {
        foreach (var kv in config.Kassalar)
        {
            string kassa = kv.Key;
            var kassaCfg = kv.Value;

            string kassaPath = Path.Combine(config.Server.SharedDataRoot, kassa);
            string sourceDebug = Path.Combine(kassaPath, "debug");
            string doneFile = Path.Combine(kassaPath, "done.ok");

            if (!Directory.Exists(sourceDebug) || File.Exists(doneFile))
                continue;

            Console.WriteLine($"📂 [{kassa}] Yeni debug tapıldı");

            if (Directory.Exists(abakDebug))
                Directory.Delete(abakDebug, true);

            CopyDirectory(sourceDebug, abakDebug);
            Console.WriteLine($"✅ [{kassa}] Debug C:\\Abak\\debug-ə kopyalandı");

            File.WriteAllText(doneFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

            Console.WriteLine("⏸ 1 dəqiqə ərzində 'davam et' yazın (deploy üçün)...");

            bool approved = await WaitForDavamEt(TimeSpan.FromMinutes(1));
            if (!approved)
            {
                Console.WriteLine("⏱ Timeout — deploy edilmədi\n");
                return;
            }

            Console.WriteLine($"🚀 [{kassa}] Deploy başlayır → {kassaCfg.DebugPath}");

            UpdateAzsConfig(kassaCfg.DebugPath, abakDebug);
            DeployToTarget(abakDebug, kassaCfg.DebugPath);

            Console.WriteLine($"🎉 [{kassa}] Debug deploy tamamlandı\n");
            return;
        }
    }

    // ================= DEPLOY =================
    static void UpdateAzsConfig(string targetDebug, string abakDebug)
    {
        string file = "AZS.exe.config";
        string src = Path.Combine(targetDebug, file);
        string dst = Path.Combine(abakDebug, file);

        if (!File.Exists(src))
        {
            Console.WriteLine("⚠️ AZS.exe.config target kassada tapılmadı");
            return;
        }

        File.Copy(src, dst, true);
        Console.WriteLine("🧩 AZS.exe.config qorundu");
    }

    static void DeployToTarget(string src, string dst)
    {
        if (Directory.Exists(dst))
        {
            string archived = dst + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            Directory.Move(dst, archived);
            Console.WriteLine($"📦 Köhnə debug arxivləndi: {archived}");
        }

        CopyDirectory(src, dst);
        Console.WriteLine("🚀 Debug deploy edildi");
    }

    // ================= CLIENT SERVER =================
    static async Task ClientServerLoop()
    {
        while (true)
        {
            try { CheckAndProcessClientServer(); }
            catch (Exception ex)
            {
                Console.WriteLine("❌ ClientServer Xəta: " + ex.Message);
            }
            await Task.Delay(60000);
        }
    }

    static void CheckAndProcessClientServer()
    {
        string incoming = Path.Combine(loadsPath, "ClientServer");
        if (!Directory.Exists(incoming))
            return;

        Console.WriteLine("✨ Yeni ClientServer tapıldı");

        CloseProcessesInFolder(mainClientServerPath);

        if (Directory.Exists(mainClientServerPath))
        {
            string archived = Path.Combine(
                loadsPath,
                "ClientServer_" + DateTime.Now.ToString("dd.MM.yyyy_HH.mm.ss")
            );
            Directory.Move(mainClientServerPath, archived);
        }

        Directory.Move(incoming, mainClientServerPath);

        string exe = Path.Combine(mainClientServerPath, "ServerQebul.exe");
        if (File.Exists(exe))
        {
            Process.Start(exe);
            Console.WriteLine("🚀 ServerQebul.exe işə salındı");
        }
    }

    static void CloseProcessesInFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;

        var exeFiles = Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories)
            .Select(f => f.ToLower()).ToList();

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.HasExited) continue;
                string path = p.MainModule?.FileName.ToLower() ?? "";
                if (exeFiles.Contains(path))
                {
                    p.Kill();
                    p.WaitForExit();
                    Console.WriteLine($"🔴 Bağlandı: {p.ProcessName}");
                }
            }
            catch { }
        }
    }

    // ================= UTIL =================
    static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);

        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), true);

        foreach (var dir in Directory.GetDirectories(src))
            CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
    }
}

// ================= CONFIG MODELS =================
class RootConfig
{
    public ServerConfig Server { get; set; }
    public Dictionary<string, KassaConfig> Kassalar { get; set; }
}

class ServerConfig
{
    public string SharedDataRoot { get; set; }
}

class KassaConfig
{
    public string Type { get; set; }
    public string DebugPath { get; set; }
}

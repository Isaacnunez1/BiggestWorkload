using System.Diagnostics;
using System.IO;
using System.Text;
using Noctera.Core.Doctor;
using Noctera.Core.Games;
using Noctera.Core.Restore;

namespace Noctera.App.Platform;

/// <summary>Reads and writes games' own settings files. Only while the game is closed; the old file is kept for Undo.</summary>
public sealed class GameSettingsService
{
    public const string Action = "game-settings";
    private readonly bool _demo;

    public GameSettingsService(bool demo, string demoFolder)
    {
        _demo = demo;
        Places = demo
            ? new GamePlaces(demoFolder, demoFolder, demoFolder)
            : new GamePlaces(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (demo) DemoGames.Create(demoFolder);
    }

    public IReadOnlyList<IGameProfile> Profiles { get; } = [new RobloxProfile()];
    public GamePlaces Places { get; }

    public bool IsRunning(IGameProfile game) =>
        !_demo && game.ExeNames.Any(exe =>
        {
            var ps = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        });

    public static string Read(string file) => File.ReadAllText(file);

    /// <summary>Writes the plan if the file is still as it was read; returns the restore point to save.</summary>
    public RestorePoint Apply(IGameProfile game, GamePlan plan, string readContent)
    {
        if (IsRunning(game)) throw new InvalidOperationException($"Close {game.Name} first: it writes its settings when it closes.");
        var bytes = File.ReadAllBytes(plan.File);
        var now = Decode(bytes, out var bom);
        if (now != readContent) throw new InvalidOperationException($"{game.Name}'s settings changed since they were read. Look again and retry.");
        Write(plan.File, plan.NewContent, bom);
        var changed = plan.Settings.Where(s => s.Changes).ToList();
        return new RestorePoint
        {
            Action = Action,
            Title = $"{game.Name} settings",
            Change = string.Join(" · ", changed.Select(c => $"{c.Setting} {c.Before} → {c.After}")),
            Previous = new Dictionary<string, string>
            {
                ["file"] = plan.File,
                ["content"] = Convert.ToBase64String(bytes),
                ["game"] = game.Id,
            },
        };
    }

    private static string Decode(byte[] bytes, out bool bom)
    {
        bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return new UTF8Encoding(false).GetString(bom ? bytes[3..] : bytes);
    }

    private static void Write(string file, string text, bool bom)
    {
        var temp = file + ".noctera";
        File.WriteAllText(temp, text, new UTF8Encoding(bom));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Puts a game's settings file back exactly as it was.</summary>
    public sealed class Undo(GameSettingsService service) : IFixHandler
    {
        public string Action => GameSettingsService.Action;

        public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
            throw new NotSupportedException("Game settings are changed from Focus › Game settings.");

        public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
        {
            var game = service.Profiles.FirstOrDefault(p => p.Id == point.Previous.GetValueOrDefault("game"));
            if (game is not null && service.IsRunning(game)) throw new InvalidOperationException($"Close {game.Name} first.");
            File.WriteAllBytes(point.Previous["file"], Convert.FromBase64String(point.Previous["content"]));
            return Task.CompletedTask;
        }
    }
}

/// <summary>Demo mode: a Roblox settings file in a temporary folder, so the page has something real to show.</summary>
internal static class DemoGames
{
    public static void Create(string folder)
    {
        var roblox = Path.Combine(folder, "Roblox");
        Directory.CreateDirectory(roblox);
        var file = Path.Combine(roblox, "GlobalBasicSettings_13.xml");
        if (File.Exists(file)) return;
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <roblox xmlns:xmime="http://www.w3.org/2005/05/xmlmime" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="http://www.roblox.com/roblox.xsd" version="4">
            	<External>null</External>
            	<External>nil</External>
            	<Item class="UserGameSettings" referent="RBXDEMO">
            		<Properties>
            			<int name="FramerateCap">-1</int>
            			<int name="GraphicsQualityLevel">5</int>
            			<float name="MasterVolume">0.8</float>
            			<token name="SavedQualityLevel">0</token>
            		</Properties>
            	</Item>
            </roblox>
            """);
    }
}

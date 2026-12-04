using System.Buffers.Binary;
using System.Text;
using Amberline.Core;
using Amberline.Scripting.BuildingBlocks.Runtime;
using Amberline.Simulation.Spells.Bb;
using static Amberline.Tests.BbM3;

namespace Amberline.Tests;

/// <summary>
/// Batch 955 (owner finding, 4 December 2026: above 390 movement speed Ezreal loses his running animation). The shipped 1.0.0.132
/// CharScriptEzreal adds EzrealFastRunAnim above 390 speed for every skin, and that buff overrides Run with Run2, a clip only the Pulsefire
/// skin's blend file has; the 132 client then plays nothing for Run. The server keeps the override from a skin whose list lacks the clip.
/// </summary>
public static class B955EzrealRunAnimationChecks
{
    [Check("scripting.b955-ezreal-above-390-gets-only-a-run-clip-his-skin-has")]
    public static void EzrealAbove390KeepsARunClipHisSkinHas()
    {
        using var match = new Match("Ezreal");
        var wire = Observe(match, Team.Order, match.Hero);
        var failures = new List<string>();
        for (var skin = 0; skin <= 5; skin++)
        {
            match.Hero.SkinId = skin;
            var before = wire.Packets.Count;
            match.Advance(2.5);
            if (match.Hero.Speed >= 390.0) failures.Add($"skin {skin}: the base speed {match.Hero.Speed} is not below 390");
            if (Buff(match.Hero, "EzrealFastRunAnim") is not null) failures.Add($"skin {skin}: EzrealFastRunAnim below 390");

            // Ghost-like haste: 305 * 1.4 = 427, above the script's 390.
            match.Module.Buffs!.Add(new BbBuffRequest(match.Hero, match.Hero, "Haste", (int)BbBuffAddType.BUFF_REPLACE_EXISTING,
                (int)BbBuffType.BUFF_Haste, 1, 25000.0, 0.0, false, new BbTable { ["MoveSpeedMod"] = 0.4 }));
            match.Advance(2.5);
            if (match.Hero.Speed <= 390.0) failures.Add($"skin {skin}: the haste speed {match.Hero.Speed} is not above 390");
            if (Buff(match.Hero, "EzrealFastRunAnim") is null) failures.Add($"skin {skin}: CharScriptEzreal added no EzrealFastRunAnim above 390");
            var sent = Overrides(wire, match.Hero, before);
            var expected = skin == 5 ? "run>Run2" : "";
            if (sent != expected) failures.Add($"skin {skin}: 0x6F sent [{sent}], expected [{expected}]");
            var held = string.Join(",", match.Hero.ScriptAnimationOverrides.Select(pair => $"{pair.Key}>{pair.Value}"));
            if (held != expected) failures.Add($"skin {skin}: the server's map is [{held}], expected [{expected}]");

            match.Module.Buffs!.RemoveAll(match.Hero, "Haste", null);
            match.Advance(2.5);
            if (Buff(match.Hero, "EzrealFastRunAnim") is not null) failures.Add($"skin {skin}: EzrealFastRunAnim stays below 390");
            if (match.Hero.ScriptAnimationOverrides.Count != 0) failures.Add($"skin {skin}: an override stays below 390");
        }
        TestAssert.Equal(0, match.Module.ScriptFailures.Count, "no script failed");
        TestAssert.True(failures.Count == 0, string.Join(" | ", failures));
    }

    /// <summary>The override pairs of the last 0x6F the observer got for <paramref name="unit"/> since packet <paramref name="from"/>.</summary>
    private static string Overrides(WireCapture wire, Entity unit, int from)
    {
        var last = wire.Packets.Skip(from).Select(item => item.Packet.Plaintext.ToArray())
            .LastOrDefault(bytes => bytes[0] == 0x6F && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1)) == unit.NetId);
        if (last is null) return "";
        var pairs = new List<string>();
        var at = 6;
        string Next()
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(last.AsSpan(at));
            var text = Encoding.ASCII.GetString(last, at + 4, length);
            at += 4 + length;
            return text;
        }
        for (var i = 0; i < last[5]; i++) pairs.Add($"{Next()}>{Next()}");
        return string.Join(",", pairs);
    }
}

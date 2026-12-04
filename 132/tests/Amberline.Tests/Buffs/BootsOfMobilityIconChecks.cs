using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Amberline.Core;
using Amberline.Core.Buffs;
using Amberline.Data;
using Amberline.Network.Protocol;
using Amberline.Network.Replication;
using Amberline.Network.Sessions;
using Amberline.Network.Transport;
using Amberline.Simulation;
using Amberline.Simulation.Combat;
using Amberline.Simulation.Stats;

namespace Amberline.Tests;

/// <summary>
/// Boots of Mobility (3117) on the wire (batch 954): its debuff reaches the wearer's client as BUFF_Internal (type 0) with the hidden byte
/// clear, whether a control or a hit comes first. The stock client never gives a type-0 buff a slot on the buff bar, so the debuff is not
/// the blank grey square the owner reported; a control on the wearer keeps its own row and its own type beside it.
/// </summary>
public static partial class ChampionLiveRegressionChecks
{
    [Check("buffs.boots-of-mobility-icon.debuff-is-internal-on-the-wire")]
    public static void BootsOfMobilityDebuffIsInternalOnTheWire()
    {
        var debuff = SpellPackets.BuffNameHash("BootsOfMobilityDebuff");
        var fear = SpellPackets.BuffNameHash("Fear");
        foreach (var hitFirst in new[] { false, true })
        {
            var label = hitFirst ? "hit first" : "control first";
            var adds = BootsWireAdds(hitFirst);
            var debuffAdds = adds.Where(entry => entry.Hash == debuff).ToList();
            TestAssert.True(debuffAdds.Count > 0, $"the boots debuff reaches the wire ({label})");
            foreach (var debuffAdd in debuffAdds)
            {
                TestAssert.True(debuffAdd.Type == 0, $"the boots debuff goes out as BUFF_Internal ({label}): type {debuffAdd.Type}");
                TestAssert.True(debuffAdd.Hidden == 0, $"the boots debuff's hidden byte is clear ({label})");
            }
            TestAssert.True(adds.Any(entry => entry.Hash == fear && entry.Type == (byte)BuffType.Fear),
                $"a control keeps its own type beside the debuff ({label})");
        }
    }

    /// <summary>
    /// Batch 958: Ezreal's <c>EzrealFastRunAnim</c> reaches his client hidden on 132, so the blank square is gone (owner decision,
    /// 4 December 2026). Boots of Mobility bought at the shop lift him above 390 speed out of combat; <c>CharScriptEzreal</c>'s
    /// <c>UpdateSelfBuffActions</c> then adds the buff as <c>BUFF_CombatEnchancer</c> (2) with <c>IsHiddenOnClient</c> false, and its
    /// script has no <c>BuffTextureName</c>: as shipped, the stock client's buff bar showed a slot with no image. The type stays 2 and the
    /// hidden byte is set. In combat (the boots' debuff) he drops below 390 and the buff goes; Boots of Speed never reach 390. 126 ships no
    /// <c>EzrealFastRunAnim</c>.
    /// </summary>
    [Check("buffs.boots-of-mobility-icon.ezreal-fast-run-buff-is-hidden")]
    public static void EzrealFastRunBuffIsHidden()
    {
        var hash = SpellPackets.BuffNameHash("EzrealFastRunAnim");
        var paths = new GameDataPaths();
        var script = Amberline.Scripting.BuildingBlocks.BbScriptLoader.Load(paths, "Spells/EzrealFastRunAnim.luaobj").Script;
        TestAssert.True(script is not null, "132 ships Spells/EzrealFastRunAnim.luaobj");
        TestAssert.True(script!.Global("BuffTextureName") is not Amberline.Scripting.BuildingBlocks.BbValue.Text { Value.Length: > 0 },
            "EzrealFastRunAnim names no BuffTextureName");

        foreach (var itemId in new[] { 3117, 1001 })
        {
            using var match = new Match("Ezreal", Team.Order, extraEnemy: true);
            var runtime = match.Runtime;
            var hero = match.Hero(0);
            var enemy = match.Hero(1);
            hero.Position = MapDefinitions.StructureVisionPositions["Fountain_T1"];
            hero.Inventory = Inventory.Empty();
            hero.Gold = 50_000.0;
            bool Shop(byte[] packet) => runtime.Session.DispatchShop(new SessionInput(1, 1, runtime.Cipher.Encrypt(packet), packet, true));
            var buy = new byte[9]; buy[0] = 0x88;
            BinaryPrimitives.WriteUInt32LittleEndian(buy.AsSpan(1), hero.NetId);
            BinaryPrimitives.WriteUInt32LittleEndian(buy.AsSpan(5), checked((uint)itemId));
            TestAssert.True(Shop([0x61, 0, 0, 0, 0]) && Shop(buy), $"the shop sells {itemId}");

            (List<(byte Type, byte Hidden)> Adds, int Removes) Watch(double seconds)
            {
                for (var t = 0.0; t < seconds; t += 1.0) runtime.Tick(1.0);
                runtime.Delivery.Flush();
                var adds = new List<(byte, byte)>();
                var removes = 0;
                foreach (var packet in match.Captures[0].Packets)
                {
                    var bytes = packet.Plaintext.Span;
                    if (bytes.Length < 10 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[1..]) != hero.NetId) continue;
                    if (SpellPackets.TryReadBuffAdd(bytes, out var add) && add.BuffNameHash == hash) adds.Add((add.BuffType, add.IsHidden));
                    if (bytes[0] == 0x80 && BinaryPrimitives.ReadUInt32LittleEndian(bytes[6..]) == hash) removes++;
                }
                match.Clear();
                return (adds, removes);
            }

            var calm = Watch(3.0);
            if (itemId == 1001)
            {
                TestAssert.True(hero.Speed < 390.0, $"Boots of Speed keep Ezreal under 390: {hero.Speed}");
                TestAssert.Equal(0, calm.Adds.Count, "no EzrealFastRunAnim with Boots of Speed");
                continue;
            }
            TestAssert.True(hero.Speed > 390.0, $"Boots of Mobility lift Ezreal above 390 out of combat: {hero.Speed}");
            TestAssert.Equal(1, calm.Adds.Count, "out of combat: one EzrealFastRunAnim add");
            TestAssert.Equal(((byte)BuffType.CombatEnhancer, (byte)1), calm.Adds[0], "out of combat: BUFF_CombatEnchancer, hidden");
            // A client that sees Ezreal for the first time (reconnect, first sight) gets the buff from the replay snapshot: hidden too.
            var late = new Capture();
            runtime.Delivery.AddObserver(new ReplicationObserver(100, hero.Team, hero.NetId, late, ready: true));
            runtime.Delivery.Flush();
            var replayed = late.Packets.Select(packet => SpellPackets.TryReadBuffAdd(packet.Plaintext.Span, out var add) ? add : default)
                .Where(add => add.TargetNetId == hero.NetId && add.BuffNameHash == hash).ToList();
            TestAssert.Equal(1, replayed.Count, "the replay snapshot sends the buff once");
            TestAssert.Equal(((byte)BuffType.CombatEnhancer, (byte)1), (replayed[0].BuffType, replayed[0].IsHidden), "the replayed add is hidden");

            runtime.Combat.ApplyHit(enemy.NetId, hero.NetId, 10.0, DamageType.Physical, DamageSourceKind.Basic);
            var fight = Watch(3.0);
            TestAssert.True(hero.Speed < 390.0, $"in combat the boots' debuff drops Ezreal under 390: {hero.Speed}");
            TestAssert.Equal(1, fight.Removes, "in combat: the buff is removed");

            var after = Watch(8.0);
            TestAssert.Equal(1, after.Adds.Count, "out of combat again: the buff is back");
            TestAssert.Equal(((byte)BuffType.CombatEnhancer, (byte)1), after.Adds[0], "the re-add is hidden too");
        }
    }

    /// <summary>The name hash, type and hidden byte of each 0xBF/0xC0 buff add one wearer's client receives in a fresh match with Boots of Mobility.</summary>
    private static List<(uint Hash, byte Type, byte Hidden)> BootsWireAdds(bool hitFirst)
    {
        var adds = new List<(uint Hash, byte Type, byte Hidden)>();
        using var match = new Match("Annie", Team.Order, extraEnemy: true);
        var runtime = match.Runtime;
        var hero = match.Hero(0);
        var enemy = match.Hero(1);
        hero.Inventory = [new InventorySlot(3117), null, null, null, null, null];
        runtime.Tick(0.01);
        runtime.HeroStats.Refresh(hero);
        runtime.Tick(1.1);
        void Collect()
        {
            runtime.Delivery.Flush();
            foreach (var packet in match.Captures[0].Packets)
            {
                var bytes = packet.Plaintext.Span;
                if (bytes.Length < 5 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[1..]) != hero.NetId) continue;
                if (bytes[0] == SpellPackets.BuffAddOpcode && SpellPackets.TryReadBuffAdd(bytes, out var add))
                    adds.Add((add.BuffNameHash, add.BuffType, add.IsHidden));
            }
            match.Clear();
        }

        runtime.Tick(1.0);
        Collect();
        if (hitFirst)
        {
            runtime.Combat.ApplyHit(enemy.NetId, hero.NetId, 10.0, DamageType.Physical, DamageSourceKind.Basic);
            Collect();
            runtime.Combat.ApplyHit(hero.NetId, enemy.NetId, 10.0, DamageType.Physical, DamageSourceKind.Basic);
            Collect();
        }
        runtime.Buffs.AddBuff(hero, "Fear", BuffType.Fear, 2.0, enemy.NetId);
        Collect();
        runtime.Tick(6.0);
        Collect();
        return adds;
    }
}

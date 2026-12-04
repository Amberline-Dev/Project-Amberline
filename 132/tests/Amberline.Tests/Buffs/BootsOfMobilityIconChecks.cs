using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Amberline.Core;
using Amberline.Core.Buffs;
using Amberline.Data;
using Amberline.Network.Protocol;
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

#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

// Retail HistoricBonus (Weapon.cpp): every hit of a weapon is remembered for all who fire it. When a new hit finds HistoricBonusCount - 1 earlier
// ones inside HistoricBonusRadius and no older than HistoricBonusTime, HistoricBonusWeapon is created where it landed and the memory is cleared.
// Inferno Cannon 3 shells and MiG napalm 8 missiles in 3 s make a firestorm: after 800 ms it damages everything within radius 90 every 500 ms for
// the rest of its 6 s (FirestormDynamicGeometryInfoUpdate), 11 pulses.

using System.Collections.Generic;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public static class GeneralsHistoricRules
	{
		/// <summary>Remembers the hit, or returns true and forgets all when it is the Count-th close one.</summary>
		public static bool Completes(List<(int Tick, WPos Pos)> hits, int now, WPos pos, int time, int radius, int count)
		{
			hits.RemoveAll(h => h.Tick < now - time);
			var near = 0;
			foreach (var h in hits)
				if ((h.Pos - pos).HorizontalLengthSquared < (long)radius * radius)
					near++;

			if (near >= count - 1)
			{
				hits.Clear();
				return true;
			}

			hits.Add((now, pos));
			return false;
		}
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Counts weapon hits for GeneralsHistoricBonus warheads and keeps their bonus weapons firing.")]
	public class GeneralsHistoricHitsInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsHistoricHits(); }
	}

	public class GeneralsHistoricHits : ITick
	{
		sealed class Storm
		{
			public WeaponInfo Weapon;
			public WPos Pos;
			public Actor FiredBy;
			public int Wait, Interval, Left;
		}

		readonly Dictionary<string, List<(int Tick, WPos Pos)>> hits = [];
		readonly List<Storm> storms = [];

		public bool Register(string key, int now, WPos pos, int time, int radius, int count)
		{
			if (!hits.TryGetValue(key, out var list))
				hits.Add(key, list = []);

			return GeneralsHistoricRules.Completes(list, now, pos, time, radius, count);
		}

		public void Start(WeaponInfo weapon, WPos pos, Actor firedBy, int delay, int interval, int pulses)
		{
			Log.Write("debug", "GeneralsHistoricBonus: started at " + pos + " tick " + firedBy.World.WorldTick);
			storms.Add(new Storm { Weapon = weapon, Pos = pos, FiredBy = firedBy, Wait = delay, Interval = interval, Left = pulses });
		}

		void ITick.Tick(Actor self)
		{
			for (var i = storms.Count - 1; i >= 0; i--)
			{
				var s = storms[i];
				if (--s.Wait > 0)
					continue;

				s.Wait = s.Interval;
				var storm = s;
				self.World.AddFrameEndTask(_ => storm.Weapon.Impact(Target.FromPos(storm.Pos), storm.FiredBy));
				if (--s.Left <= 0)
					storms.RemoveAt(i);
			}
		}
	}
}

namespace OpenRA.Mods.Generals.Warheads
{
	using OpenRA.Mods.Generals.Traits;

	[Desc("Counts this weapon's hits; enough of them close together start a bonus weapon that pulses where the last one landed.")]
	public class GeneralsHistoricBonusWarhead : Warhead, IRulesetLoaded<WeaponInfo>
	{
		[WeaponReference]
		[FieldLoader.Require]
		[Desc("Weapon of the pulses that start when enough hits land together.")]
		public readonly string Weapon = null;

		[Desc("Hits that share this key are counted together. Defaults to Weapon.")]
		public readonly string Key = null;

		[Desc("Ticks a hit is remembered.")]
		public readonly int Time = 90;

		[Desc("Distance within which hits count as landing together.")]
		public readonly WDist Radius = new(683);

		[Desc("Number of close hits that start the pulses.")]
		public readonly int Count = 3;

		[Desc("Ticks before the first pulse.")]
		public readonly int InitialDelay = 24;

		[Desc("Ticks between two pulses.")]
		public readonly int Interval = 15;

		[Desc("Number of pulses.")]
		public readonly int Pulses = 11;

		WeaponInfo weapon;

		public void RulesetLoaded(Ruleset rules, WeaponInfo info)
		{
			if (!rules.Weapons.TryGetValue(Weapon.ToLowerInvariant(), out weapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{Weapon.ToLowerInvariant()}'");
		}

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid)
				return;

			var firedBy = args.SourceActor;
			var world = firedBy.World;
			var tracker = world.WorldActor.TraitOrDefault<GeneralsHistoricHits>();
			var pos = target.CenterPosition;
			if (tracker != null && tracker.Register(Key ?? Weapon, world.WorldTick, pos, Time, Radius.Length, Count))
				tracker.Start(weapon, pos, firedBy, InitialDelay, Interval, Pulses);
		}
	}
}

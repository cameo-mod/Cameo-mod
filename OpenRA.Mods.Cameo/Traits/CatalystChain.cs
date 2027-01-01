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

using System;
using System.Collections.Generic;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	internal sealed class CatalystChainState
	{
		public readonly HashSet<Actor> Seen = [];
		public int Catalyzed;
	}

	internal sealed class CatalystFuse
	{
		public Actor Target;
		public OpenRA.Player Owner;
		public Actor Instigator;
		public CatalystChainState Chain;
		public int FuseTicks;
		public int DetonateTick;
		public int Depth;
		public bool Active;
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Manages the Scrin Catalyst Cannon chain reaction: timed fuses, bounded propagation,",
		"per-actor immunity cooldown and detonation. Add to the world actor.")]
	public class CatalystChainInfo : TraitInfo, IRulesetLoaded
	{
		[Desc("Maximum propagation depth from the initial hit (initial hit is depth 0).")]
		public readonly int MaxChainDepth = 10;

		[Desc("Maximum number of actors catalyzed by a single chain reaction.")]
		public readonly int MaxChainTargets = 64;

		[Desc("Ticks an actor cannot be catalyzed again after detonating.")]
		public readonly int ImmuneDuration = 600;

		[Desc("Radius around a detonating actor in which further enemy or neutral actors are catalyzed.")]
		public readonly WDist ChainRadius = WDist.FromCells(2);

		[WeaponReference]
		[Desc("Weapon applied at the detonation position for the Catalyst Blast damage and effects.")]
		public readonly string BlastWeapon = null;

		[Desc("Target types that can be catalyzed.")]
		public readonly BitSet<TargetableType> ValidTargets = new("Ground", "Water", "Air");

		[Desc("Target types that cannot be catalyzed. Overrules ValidTargets.")]
		public readonly BitSet<TargetableType> InvalidTargets = new("wall", "Husk", "Creep");

		[Desc("Image used for the catalyzed fuse overlay.")]
		public readonly string FuseOverlayImage = "scrin_fx_catalyst_fuse";

		[SequenceReference(nameof(FuseOverlayImage))]
		[Desc("Sequence used for the catalyzed fuse overlay.")]
		public readonly string FuseOverlaySequence = "idle";

		[PaletteReference]
		[Desc("Palette used for the catalyzed fuse overlay.")]
		public readonly string FuseOverlayPalette = "scrin_projectiles";

		[Desc("RGB tint multiplied into the fuse overlay (RRGGBB).")]
		public readonly Color FuseOverlayTint = Color.FromArgb(102, 255, 184);

		[Desc("World offset added to the fused actor's center position for the overlay.")]
		public readonly WVec FuseOverlayOffset = WVec.Zero;

		public WeaponInfo BlastWeaponInfo { get; private set; }

		public override object Create(ActorInitializer init) { return new CatalystChain(init, this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (string.IsNullOrEmpty(BlastWeapon))
				throw new YamlException("CatalystChain requires BlastWeapon.");

			var weapon = BlastWeapon.ToLowerInvariant();
			if (!rules.Weapons.TryGetValue(weapon, out var blastWeapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{weapon}'");

			BlastWeaponInfo = blastWeapon;

			if (MaxChainDepth < 0)
				throw new YamlException("CatalystChain MaxChainDepth must not be negative.");

			if (MaxChainTargets < 1)
				throw new YamlException("CatalystChain MaxChainTargets must be at least 1.");

			if (ImmuneDuration < 0)
				throw new YamlException("CatalystChain ImmuneDuration must not be negative.");

			if (ChainRadius.Length <= 0)
				throw new YamlException("CatalystChain ChainRadius must be positive.");
		}
	}

	public sealed class CatalystChain : ITick
	{
		static readonly BitSet<DamageType> CatalystDamageTypes = new("Catalyst", "DefaultDeath");

		readonly World world;
		readonly CatalystChainInfo info;
		readonly List<CatalystFuse> fuses = [];
		readonly Dictionary<Actor, CatalystFuse> activeFuses = [];
		readonly Dictionary<Actor, int> immuneUntil = [];
		int immunePruneTick;

		public CatalystChain(ActorInitializer init, CatalystChainInfo info)
		{
			world = init.World;
			this.info = info;
		}

		public CatalystChainInfo Info => info;

		/// <summary>Catalyzes a directly hit actor (if any) and every valid enemy or neutral actor around an impact position.</summary>
		public void CatalyzeArea(WPos pos, WDist range, Actor firedBy, int fuseTicks, Actor directTarget = null)
		{
			if (firedBy == null || firedBy.Owner == null)
				return;

			var chain = new CatalystChainState();
			var now = world.WorldTick;

			// Directly hit large structures can have their center far from the impact
			// point, so catalyze the projectile's target before the area scan.
			if (directTarget != null)
				TryCreateFuse(directTarget, firedBy.Owner, firedBy, fuseTicks, chain, 0, now);

			var candidates = new List<Actor>();
			foreach (var a in world.FindActorsInCircle(pos, range))
				if (IsValidCatalystTarget(a))
					candidates.Add(a);

			candidates.Sort((a, b) => a.ActorID.CompareTo(b.ActorID));

			foreach (var a in candidates)
				TryCreateFuse(a, firedBy.Owner, firedBy, fuseTicks, chain, 0, now);
		}

		bool IsValidCatalystTarget(Actor actor)
		{
			if (actor == null || actor.IsDead || !actor.IsInWorld || actor.Owner == null)
				return false;

			if (!actor.Info.HasTraitInfo<IHealthInfo>())
				return false;

			var types = actor.GetEnabledTargetTypes();
			if (types.IsEmpty)
				return false;

			return types.Overlaps(info.ValidTargets) && !types.Overlaps(info.InvalidTargets);
		}

		static bool IsHostileOrNeutral(OpenRA.Player catalystOwner, OpenRA.Player victimOwner)
		{
			if (catalystOwner == null || victimOwner == null)
				return false;

			var relationship = catalystOwner.RelationshipWith(victimOwner);
			return relationship == PlayerRelationship.Enemy || relationship == PlayerRelationship.Neutral;
		}

		bool TryCreateFuse(Actor target, OpenRA.Player owner, Actor instigator, int fuseTicks, CatalystChainState chain, int depth, int now)
		{
			if (!IsValidCatalystTarget(target))
				return false;

			if (!IsHostileOrNeutral(owner, target.Owner))
				return false;

			if (activeFuses.ContainsKey(target))
				return false;

			if (immuneUntil.TryGetValue(target, out var immuneTick) && now < immuneTick)
				return false;

			if (depth > info.MaxChainDepth)
				return false;

			if (chain.Seen.Contains(target) || chain.Catalyzed >= info.MaxChainTargets)
				return false;

			fuseTicks = Math.Max(1, fuseTicks);
			var fuse = new CatalystFuse
			{
				Target = target,
				Owner = owner,
				Instigator = instigator,
				Chain = chain,
				FuseTicks = fuseTicks,
				DetonateTick = now + fuseTicks,
				Depth = depth,
				Active = true
			};

			chain.Seen.Add(target);
			chain.Catalyzed++;
			activeFuses.Add(target, fuse);
			fuses.Add(fuse);

			var overlay = new CatalystFuseOverlay(world, target, fuse, info);
			world.AddFrameEndTask(w => w.Add(overlay));
			return true;
		}

		void ITick.Tick(Actor self)
		{
			var now = world.WorldTick;

			if (fuses.Count > 0)
			{
				List<CatalystFuse> due = null;
				for (var i = fuses.Count - 1; i >= 0; i--)
				{
					var fuse = fuses[i];
					var target = fuse.Target;

					if (!fuse.Active || target == null || target.IsDead || !target.IsInWorld || target.Owner == null
						|| !IsHostileOrNeutral(fuse.Owner, target.Owner))
					{
						fuses.RemoveAt(i);
						RemoveActive(fuse);
						fuse.Active = false;
						continue;
					}

					if (now >= fuse.DetonateTick)
					{
						fuses.RemoveAt(i);
						due ??= [];
						due.Add(fuse);
					}
				}

				if (due != null)
				{
					due.Sort((a, b) => a.Target.ActorID.CompareTo(b.Target.ActorID));
					foreach (var fuse in due)
						Detonate(fuse);
				}
			}

			if (immuneUntil.Count > 0 && ++immunePruneTick >= 25)
			{
				immunePruneTick = 0;
				PruneImmune(now);
			}
		}

		void RemoveActive(CatalystFuse fuse)
		{
			if (fuse.Target != null && activeFuses.TryGetValue(fuse.Target, out var active) && active == fuse)
				activeFuses.Remove(fuse.Target);
		}

		void PruneImmune(int now)
		{
			if (immuneUntil.Count == 0)
				return;

			List<Actor> expired = null;
			foreach (var kv in immuneUntil)
			{
				if (now >= kv.Value || kv.Key == null || kv.Key.IsDead || !kv.Key.IsInWorld)
				{
					expired ??= [];
					expired.Add(kv.Key);
				}
			}

			if (expired != null)
				foreach (var a in expired)
					immuneUntil.Remove(a);
		}

		void Detonate(CatalystFuse fuse)
		{
			fuse.Active = false;
			RemoveActive(fuse);

			var target = fuse.Target;
			if (target == null || target.IsDead || !target.IsInWorld || target.Owner == null)
				return;

			var owner = fuse.Owner;
			if (!IsHostileOrNeutral(owner, target.Owner))
				return;

			var now = world.WorldTick;
			var detonationPos = target.CenterPosition;

			// Strict per-actor cooldown. Even if a catalyzed actor somehow survives its
			// own detonation, it cannot be catalyzed again while this cooldown holds.
			immuneUntil[target] = now + info.ImmuneDuration;

			var attacker = ResolveAttacker(fuse);
			target.Kill(attacker ?? target, CatalystDamageTypes);

			if (attacker != null && info.BlastWeaponInfo != null)
				info.BlastWeaponInfo.Impact(Target.FromPos(detonationPos), attacker);

			Propagate(detonationPos, fuse, now);
		}

		Actor ResolveAttacker(CatalystFuse fuse)
		{
			// Projectile impacts and fuses keep their owner after the original shooter
			// dies; warheads only require Owner and World from the source actor.
			if (fuse.Instigator != null && fuse.Instigator.Owner == fuse.Owner)
				return fuse.Instigator;

			// Deterministic fallback when the original shooter is gone or changed owner.
			Actor best = null;
			foreach (var a in world.Actors)
			{
				if (a == null || a == fuse.Target || a.Owner != fuse.Owner || a.IsDead || !a.IsInWorld || a.OccupiesSpace == null)
					continue;

				if (best == null || a.ActorID < best.ActorID)
					best = a;
			}

			return best;
		}

		void Propagate(WPos pos, CatalystFuse parent, int now)
		{
			if (parent.Owner == null || parent.Chain == null)
				return;

			if (parent.Depth >= info.MaxChainDepth || parent.Chain.Catalyzed >= info.MaxChainTargets)
				return;

			var candidates = new List<Actor>();
			foreach (var a in world.FindActorsInCircle(pos, info.ChainRadius))
			{
				if (a == null || a == parent.Target || !IsValidCatalystTarget(a))
					continue;

				if (a.Owner == null || !IsHostileOrNeutral(parent.Owner, a.Owner))
					continue;

				if (activeFuses.ContainsKey(a) || parent.Chain.Seen.Contains(a))
					continue;

				if (immuneUntil.TryGetValue(a, out var immuneTick) && now < immuneTick)
					continue;

				candidates.Add(a);
			}

			candidates.Sort((a, b) => a.ActorID.CompareTo(b.ActorID));

			foreach (var a in candidates)
			{
				if (parent.Chain.Catalyzed >= info.MaxChainTargets)
					break;

				TryCreateFuse(a, parent.Owner, parent.Instigator, parent.FuseTicks, parent.Chain, parent.Depth + 1, now);
			}
		}
	}
}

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
using System.Runtime.CompilerServices;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Common;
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

	internal sealed class CatalystDetonation
	{
		public CatalystFuse Fuse;
		public Actor Target;
		public WPos Position;
		public WPos[] SourcePoints;
		public WDist SourceOuterRadius;
		public OpenRA.Player Owner;
		public Actor Instigator;
		public CatalystChainState Chain;
		public int FuseTicks;
		public int Depth;
	}

	internal sealed class CatalystSequenceCache
	{
		public readonly Dictionary<string, HashSet<string>> Sequences = new(StringComparer.OrdinalIgnoreCase);
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Manages the Scrin Catalyst Cannon chain reaction: timed fuses, bounded propagation,",
		"per-actor immunity cooldown and detonation. Add to the world actor.")]
	public class CatalystChainInfo : TraitInfo, IRulesetLoaded
	{
		static readonly ConditionalWeakTable<ModData, CatalystSequenceCache> SequenceCaches = new();

		[Desc("Maximum propagation depth from the initial hit (initial hit is depth 0).")]
		public readonly int MaxChainDepth = 10;

		[Desc("Maximum number of actors catalyzed by a single chain reaction.")]
		public readonly int MaxChainTargets = 64;

		[Desc("Ticks an actor cannot be catalyzed again after detonating. Must be at least 1.")]
		public readonly int ImmuneDuration = 600;

		[Desc("Radius around a detonating actor in which further enemy or neutral actors are catalyzed.")]
		public readonly WDist ChainRadius = WDist.FromCells(2);

		[WeaponReference]
		[Desc("Weapon applied at the detonation position for the Catalyst Blast damage and effects.",
			"If absent, the catalyst trait is a safe no-op.")]
		public readonly string BlastWeapon = null;

		[Desc("Target types that can be catalyzed.")]
		public readonly BitSet<TargetableType> ValidTargets = new("Ground", "Water");

		[Desc("Target types that cannot be catalyzed. Overrules ValidTargets.")]
		public readonly BitSet<TargetableType> InvalidTargets = new("wall", "Husk", "Creep", "Bridge", "BridgeHut");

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
			BlastWeaponInfo = null;
			if (!string.IsNullOrEmpty(BlastWeapon) && rules.Weapons.TryGetValue(BlastWeapon.ToLowerInvariant(), out var blastWeapon))
				BlastWeaponInfo = blastWeapon;

			if (MaxChainDepth < 0)
				throw new YamlException("CatalystChain MaxChainDepth must not be negative.");

			if (MaxChainTargets < 1)
				throw new YamlException("CatalystChain MaxChainTargets must be at least 1.");

			if (ImmuneDuration < 1)
				throw new YamlException("CatalystChain ImmuneDuration must be at least 1.");

			if (ChainRadius.Length <= 0)
				throw new YamlException("CatalystChain ChainRadius must be positive.");

			if (string.IsNullOrEmpty(FuseOverlayImage))
				throw new YamlException("CatalystChain requires FuseOverlayImage.");

			if (string.IsNullOrEmpty(FuseOverlaySequence))
				throw new YamlException("CatalystChain requires FuseOverlaySequence.");

			if (Game.ModData != null && !HasSequence(Game.ModData, FuseOverlayImage, FuseOverlaySequence))
				throw new YamlException($"CatalystChain FuseOverlaySequence '{FuseOverlaySequence}' is not defined on image '{FuseOverlayImage}'.");
		}

		static bool HasSequence(ModData modData, string image, string sequence)
		{
			var cache = SequenceCaches.GetValue(modData, m =>
			{
				var result = new CatalystSequenceCache();
				foreach (var node in MiniYaml.Load(m.DefaultFileSystem, m.Manifest.Sequences, null))
				{
					if (node.Key.StartsWith(ActorInfo.AbstractActorPrefix))
						continue;

					var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					if (node.Value != null)
						foreach (var sequenceNode in node.Value.Nodes)
							names.Add(sequenceNode.Key);

					result.Sequences[node.Key] = names;
				}

				return result;
			});

			return cache.Sequences.TryGetValue(image, out var sequences) && sequences.Contains(sequence);
		}
	}

	public sealed class CatalystChain : ITick
	{
		const int HalfCell = 512;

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

		/// <summary>Catalyzes a directly hit actor (if within reach) and valid enemy or neutral actors around an impact position.</summary>
		public void CatalyzeArea(WPos pos, WDist range, Actor firedBy, int fuseTicks, Actor directTarget = null)
		{
			// Graceful no-op when the blast weapon is absent from the active ruleset.
			if (info.BlastWeaponInfo == null)
				return;

			if (firedBy == null || firedBy.Owner == null)
				return;

			var chain = new CatalystChainState();
			var now = world.WorldTick;

			if (directTarget != null && IsWithinCatalystRange(directTarget, pos, range))
				TryCreateFuse(directTarget, firedBy.Owner, firedBy, fuseTicks, chain, 0, now);

			foreach (var a in FindTargetsInRange(pos, range))
				TryCreateFuse(a, firedBy.Owner, firedBy, fuseTicks, chain, 0, now);
		}

		public static bool IsWithinCatalystRange(Actor actor, WPos pos, WDist range)
		{
			if (actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld || actor.OccupiesSpace == null)
				return false;

			foreach (var targetPos in actor.EnabledTargetablePositions)
				if (targetPos is HitShape shape && shape.DistanceFromEdge(actor, pos).Length <= range.Length)
					return true;

			return false;
		}

		List<Actor> FindTargetsInRange(WPos pos, WDist range)
		{
			var candidates = new List<Actor>();
			// Broad phase, then exact edge-to-edge HitShape distance, matching SpreadDamageWarhead.
			foreach (var a in world.FindActorsOnCircle(pos, range))
				if (IsValidCatalystTarget(a) && IsWithinCatalystRange(a, pos, range))
					candidates.Add(a);

			candidates.Sort((a, b) => a.ActorID.CompareTo(b.ActorID));
			return candidates;
		}

		void CaptureSourceGeometry(CatalystDetonation detonation)
		{
			var sourcePoints = new List<WPos>();
			if (detonation.Target != null && detonation.Target.OccupiesSpace != null)
				foreach (var (cell, _) in detonation.Target.OccupiesSpace.OccupiedCells())
					sourcePoints.Add(world.Map.CenterOfCell(cell));

			if (sourcePoints.Count == 0)
				sourcePoints.Add(detonation.Position);

			var maxDistance = 0;
			foreach (var sourcePoint in sourcePoints)
			{
				var distance = (sourcePoint - detonation.Position).HorizontalLength;
				if (distance > maxDistance)
					maxDistance = distance;
			}

			detonation.SourcePoints = sourcePoints.ToArray();
			detonation.SourceOuterRadius = new WDist(maxDistance + HalfCell);
		}

		bool IsWithinCatalystSourceRange(Actor candidate, WPos[] sourcePoints, WDist range)
		{
			if (candidate == null || candidate.IsDead || candidate.Disposed || !candidate.IsInWorld
				|| candidate.OccupiesSpace == null || sourcePoints == null || sourcePoints.Length == 0)
				return false;

			var limit = range.Length + HalfCell;
			foreach (var sourcePoint in sourcePoints)
				foreach (var targetPos in candidate.EnabledTargetablePositions)
					if (targetPos is HitShape shape && shape.DistanceFromEdge(candidate, sourcePoint).Length <= limit)
						return true;

			return false;
		}

		List<Actor> FindTargetsInSourceRange(CatalystDetonation parent)
		{
			var candidates = new List<Actor>();
			var searchRange = info.ChainRadius + parent.SourceOuterRadius;
			foreach (var a in world.FindActorsOnCircle(parent.Position, searchRange))
				if (IsValidCatalystTarget(a) && IsWithinCatalystSourceRange(a, parent.SourcePoints, info.ChainRadius))
					candidates.Add(a);

			candidates.Sort((a, b) => a.ActorID.CompareTo(b.ActorID));
			return candidates;
		}

		bool IsValidCatalystTarget(Actor actor)
		{
			if (actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld || actor.Owner == null || actor.OccupiesSpace == null)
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

		bool IsValidFuse(CatalystFuse fuse)
		{
			if (fuse == null || !fuse.Active || fuse.Owner == null || fuse.Chain == null)
				return false;

			var target = fuse.Target;
			return IsValidCatalystTarget(target) && IsHostileOrNeutral(fuse.Owner, target.Owner);
		}

		bool TryCreateFuse(Actor target, OpenRA.Player owner, Actor instigator, int fuseTicks, CatalystChainState chain, int depth, int now)
		{
			if (info.BlastWeaponInfo == null)
				return false;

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
				List<CatalystDetonation> detonations = null;
				for (var i = fuses.Count - 1; i >= 0; i--)
				{
					var fuse = fuses[i];
					if (!IsValidFuse(fuse))
					{
						fuses.RemoveAt(i);
						RemoveActive(fuse);
						fuse.Active = false;
						continue;
					}

					if (now < fuse.DetonateTick)
						continue;

					fuses.RemoveAt(i);
					detonations ??= [];

					// Snapshot before any sibling damage/blast so every co-due fuse still
					// detonates from its own captured position/geometry even if killed this tick.
					var detonation = new CatalystDetonation
					{
						Fuse = fuse,
						Target = fuse.Target,
						Position = fuse.Target.CenterPosition,
						Owner = fuse.Owner,
						Instigator = fuse.Instigator,
						Chain = fuse.Chain,
						FuseTicks = fuse.FuseTicks,
						Depth = fuse.Depth
					};

					CaptureSourceGeometry(detonation);
					detonations.Add(detonation);
				}

				if (detonations != null)
				{
					detonations.Sort((a, b) => a.Target.ActorID.CompareTo(b.Target.ActorID));
					foreach (var detonation in detonations)
						Detonate(detonation, now);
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

		void Detonate(CatalystDetonation detonation, int now)
		{
			var fuse = detonation.Fuse;
			fuse.Active = false;
			RemoveActive(fuse);

			if (detonation.Owner == null)
				return;

			// Strict per-actor cooldown from this detonation onward, even if the target
			// survives (shields, armor, etc.) or another co-due blast kills it first.
			if (detonation.Target != null && detonation.Target.OccupiesSpace != null)
				immuneUntil[detonation.Target] = now + info.ImmuneDuration;

			var target = detonation.Target;
			var targetHealth = target != null && !target.Disposed ? target.TraitOrDefault<IHealth>() : null;
			var hullBefore = targetHealth?.HP ?? 0;

			var attacker = ResolveAttacker(detonation);
			if (info.BlastWeaponInfo != null)
			{
				var blastTarget = Target.FromPos(detonation.Position);
				var blastArgs = new WarheadArgs
				{
					Weapon = info.BlastWeaponInfo,
					SourceActor = attacker,
					Source = detonation.Position,
					ImpactPosition = detonation.Position,
					WeaponTarget = blastTarget,
					ImpactOrientation = WRot.None
				};

				info.BlastWeaponInfo.Impact(blastTarget, blastArgs);
			}

			// Shields and invulnerability can absorb the blast while leaving hull HP
			// intact. Only continue the chain when the detonating actor died or its
			// hull actually took damage; no IHealth trait preserves legacy propagation.
			var shouldPropagate = targetHealth == null
				|| target.IsDead
				|| targetHealth.HP < hullBefore;

			if (shouldPropagate)
				Propagate(detonation, now);
		}

		Actor ResolveAttacker(CatalystDetonation detonation)
		{
			var instigator = detonation.Instigator;
			if (instigator != null && !instigator.IsDead && !instigator.Disposed && instigator.IsInWorld
				&& instigator.Owner == detonation.Owner)
				return instigator;

			return detonation.Owner.PlayerActor ?? world.WorldActor;
		}

		void Propagate(CatalystDetonation parent, int now)
		{
			if (parent.Owner == null || parent.Chain == null)
				return;

			if (parent.Depth >= info.MaxChainDepth || parent.Chain.Catalyzed >= info.MaxChainTargets)
				return;

			foreach (var a in FindTargetsInSourceRange(parent))
			{
				if (a == parent.Target)
					continue;

				if (!IsHostileOrNeutral(parent.Owner, a.Owner))
					continue;

				if (activeFuses.ContainsKey(a) || parent.Chain.Seen.Contains(a))
					continue;

				if (immuneUntil.TryGetValue(a, out var immuneTick) && now < immuneTick)
					continue;

				if (parent.Chain.Catalyzed >= info.MaxChainTargets)
					break;

				TryCreateFuse(a, parent.Owner, parent.Instigator, parent.FuseTicks, parent.Chain, parent.Depth + 1, now);
			}
		}
	}
}

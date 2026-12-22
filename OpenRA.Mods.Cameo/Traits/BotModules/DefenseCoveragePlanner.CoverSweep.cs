#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class DefenseCoveragePlanner
	{
		internal readonly record struct CoverBuilding(Actor Actor, CPos Cell, int Range);
		ImmutableSortedDictionary<uint, CoverBuilding> coverAssets = ImmutableSortedDictionary<uint, CoverBuilding>.Empty;
		ImmutableSortedDictionary<uint, CoverBuilding> coverTurrets = ImmutableSortedDictionary<uint, CoverBuilding>.Empty;
		internal ImmutableSortedDictionary<uint, CoverBuilding> CoverAssets => coverAssets;
		internal ImmutableSortedDictionary<uint, CoverBuilding> CoverTurrets => coverTurrets;

		void CoverAdded(Actor actor)
		{
			if (actor.Info.HasTraitInfo<AttackBaseInfo>())
			{
				var range = BaseBuilderQueueEvalCA.IsDedicatedAntiAir(actor.Info) ? 0 : MaxRangeCells(actor.Info);
				if (range > 0)
					coverTurrets = coverTurrets.SetItem(actor.ActorID, new CoverBuilding(actor, actor.Location, range));
			}
			else
				coverAssets = coverAssets.SetItem(actor.ActorID, new CoverBuilding(actor, actor.Location, 0));
		}

		void CoverRemoved(Actor actor)
		{
			coverAssets = coverAssets.Remove(actor.ActorID);
			coverTurrets = coverTurrets.Remove(actor.ActorID);
		}

		internal bool OnCoverLane(CPos home, CPos cell)
		{
			var bearing = cell - home;
			return bearing.LengthSquared != 0 && LanesArmed && lanes != null
				&& lanes.Weight(DefenseLanes.Bucket(bearing.X, bearing.Y, lanes.Buckets)) > 0;
		}

		internal static bool ObjectiveDefenseActive(Actor actor)
		{
			foreach (var attack in actor.TraitsImplementing<AttackBase>())
				if (!attack.IsTraitDisabled && !attack.IsTraitPaused)
					return true;

			return false;
		}

		// Each step visits one asset, advances one team index, or compares one turret.
		// Snapshot geometry is immutable so a DEV sample can be emitted after its tick.
		internal sealed class CoverSweep : IDisposable
		{
			readonly IEnumerator<CoverBuilding> assets;
			readonly IReadOnlyList<ImmutableSortedDictionary<uint, CoverBuilding>> defences;
			readonly bool live;
			IEnumerator<CoverBuilding> turrets;
			CoverBuilding? asset;
			int member;

			public CoverSweep(ImmutableSortedDictionary<uint, CoverBuilding> buildings,
				IReadOnlyList<ImmutableSortedDictionary<uint, CoverBuilding>> defences, bool live)
			{
				assets = buildings.Values.GetEnumerator();
				this.defences = defences;
				this.live = live;
			}

			public bool Step(OpenRA.Player owner, Action<CoverBuilding> uncovered)
			{
				if (asset == null)
				{
					if (!assets.MoveNext())
						return false;

					asset = assets.Current;
					member = 0;
					Examined++;
					return true;
				}

				if (turrets == null)
				{
					if (member < defences.Count)
						turrets = defences[member++].Values.GetEnumerator();
					else
					{
						uncovered(asset.Value);
						asset = null;
					}

					return true;
				}

				if (!turrets.MoveNext())
				{
					turrets.Dispose();
					turrets = null;
					return true;
				}

				var turret = turrets.Current;
				if (CoversCell(turret.Cell, turret.Range, asset.Value.Cell)
					&& (!live || turret.Actor.IsInWorld && !turret.Actor.IsDead
						&& (turret.Actor.Owner == owner || turret.Actor.Owner.IsAlliedWith(owner)) && ObjectiveDefenseActive(turret.Actor)))
				{
					turrets.Dispose();
					turrets = null;
					asset = null;
				}

				return true;
			}

			public int Examined { get; private set; }

			public void Dispose()
			{
				assets.Dispose();
				turrets?.Dispose();
			}
		}
	}
}

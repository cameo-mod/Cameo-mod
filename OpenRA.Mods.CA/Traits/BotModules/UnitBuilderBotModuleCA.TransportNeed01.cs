#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class TransportNeedCA
	{
		public static bool EmptyHull(bool mobile, bool cargo, bool loadedAtBirth, bool unarmed,
			bool givesPower = false, bool stores = false, bool prerequisite = false) =>
			mobile && cargo && !loadedAtBirth && unarmed && !givesPower && !stores && !prerequisite;

		public static bool MissionOnly(bool enabled, bool emptyHull) => enabled && emptyHull;

		public static bool NeedsOne(bool live, bool reusable, bool pending, int lastIssue, int tick) =>
			live && !reusable && !pending && lastIssue != tick;
	}

	public partial class UnitBuilderBotModuleCA
	{
		readonly HashSet<string> emptyHulls = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> hullOrders = new(StringComparer.Ordinal);
		string servingHull;

		void IndexEmptyHulls()
		{
			if (!Info.TransportNeed)
				return;

			var rules = world.Map.Rules;
			foreach (var actor in rules.Actors.Values)
			{
				if (!actor.HasTraitInfo<CargoInfo>())
					continue;

				if (TransportNeedCA.EmptyHull(actor.HasTraitInfo<MobileInfo>() || actor.HasTraitInfo<AircraftInfo>(),
					true, actor.TraitInfos<CargoInfo>().Any(c => c.InitialUnits.Length != 0),
					AirDropAdmissionCA.Unarmed(rules, actor),
					actor.TraitInfos<PowerInfo>().Any(p => p.Amount > 0),
					actor.HasTraitInfo<StoresResourcesInfo>() || actor.HasTraitInfo<StoresPlayerResourcesInfo>(),
					actor.TraitInfos<ITechTreePrerequisiteInfo>().Any(p => p.Prerequisites(actor).Any(value => !string.IsNullOrEmpty(value)))))
					emptyHulls.Add(actor.Name);
			}
		}

		public bool NeedsTransportIntent(string name) =>
			Info.TransportNeed && switchesActive && TransportNeedCA.MissionOnly(!IsTraitDisabled, emptyHulls.Contains(name));

		// The commander owns the live test. The permit belongs to one waiting intent,
		// never a name in the saved queue and never a random roll.
		public void RequestEmptyHull(string name, Func<bool> live, Func<bool> supplied)
		{
			if (!NeedsTransportIntent(name) || live == null || supplied == null)
				return;

			foreach (var observer in UnitObservers)
				observer.UnitProductionRequested(player, world.WorldTick, name);
			var intent = buildIntents.Request(name);
			intent.HullLive = live;
			intent.HullSupplied = supplied;
		}

		public bool HullPending(string type)
		{
			if (hullOrders.TryGetValue(type, out var tick) && tick == world.WorldTick)
				return true;

			var census = player.PlayerActor.TraitOrDefault<IBotProductionCensus>();
			if (census != null)
			{
				var pending = census.InFlight(type);
				if (pending > 0 || census.State != ProductionCensusState.Unavailable)
					return pending > 0;
			}

			// Also covers a disabled or absent census, without filtering busy queues.
			foreach (var pair in AIUtils.SharedQueues(world))
				if (pair.Actor.Owner == player && pair.Trait.AllQueued().Any(q => q.Item == type))
					return true;

			return false;
		}

		readonly struct HullService : IDisposable
		{
			readonly UnitBuilderBotModuleCA builder;
			readonly string previous;

			public HullService(UnitBuilderBotModuleCA builder, string name)
			{
				this.builder = builder;
				previous = builder.servingHull;
				builder.servingHull = name;
			}

			public void Dispose()
			{
				if (builder != null)
					builder.servingHull = previous;
			}
		}
	}
}

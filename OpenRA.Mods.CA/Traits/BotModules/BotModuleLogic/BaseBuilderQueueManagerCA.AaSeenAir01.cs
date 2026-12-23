#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// AA-SEEN-AIR-01 (row aa_seen_air_01): the world wiring of AaSeenAirCA. A query only: no claim, no order, no random draw.
	// Fog-honest: the air value comes from the bot's own fog memory (IBotEnemyCompositionProvider), which forgets what it has not seen for its observation
	// timeout, so the need falls again when the aircraft are gone. What an aircraft is comes from the AircraftInfo trait, never from a type list.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateAaSeenAir;
		IBotEnemyCompositionProvider aaSeenProvider;
		bool aaSeenProviderResolved;
		int aaSeenTick = -1;
		long aaSeenValue;
		int aaSeenLastNeed = -1;

		/// <summary>
		/// The AA-FIRST-01 need, raised by the seen enemy air value. Called only after a real air sighting and with a buildable anti-air type.
		/// pastHold = the caller is the doctrine hold (DOCTRINE-FINISH-01): only twice the AA-FIRST-01 number passes it.
		/// </summary>
		int AaSeenNeed(int need, List<AaFirstCA.Defence> buildable, bool pastHold)
		{
			if (!baseBuilder.AaSeenAirArmed || ablateAaSeenAir.Off(player, AblationIds.AaSeenAir01))
				return need;

			if (aaSeenTick < 0 || world.WorldTick - aaSeenTick >= AaSeenAirCA.RefreshTicks)
			{
				aaSeenTick = world.WorldTick;
				aaSeenValue = AaSeenValue();
			}

			// The cheapest type of the class AA-FIRST-01 offers: dedicated anti-air when one is buildable, else the defences that hit air.
			var dedicated = buildable.Any(d => d.Dedicated);
			var cost = 0;
			foreach (var d in buildable)
			{
				if (dedicated && !d.Dedicated)
					continue;

				var c = world.Map.Rules.Actors.TryGetValue(d.Name, out var info) ? info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0 : 0;
				if (c > 0 && (cost == 0 || c < cost))
					cost = c;
			}

			var gain = RefineryLearn.Resolve(aaFirstKnobs, AaSeenAirCA.GainKnob, AaSeenAirCA.PriorGain, AaSeenAirCA.MinGain, AaSeenAirCA.MaxGain);
			var seen = AaSeenAirCA.Need(need, aaSeenValue, gain, cost);
			if (seen != aaSeenLastNeed)
			{
				aaSeenLastNeed = seen;
				AaSeenLog(need, seen, gain, cost);
			}

			return pastHold ? AaSeenAirCA.PastHold(need, seen) : seen;
		}

		/// <summary>The remembered enemy combat value that flies. 0 when the bot does not observe through fog: no provider is no sighting.</summary>
		long AaSeenValue()
		{
			if (!aaSeenProviderResolved)
			{
				aaSeenProvider = player.PlayerActor.TraitsImplementing<IBotEnemyCompositionProvider>().FirstOrDefault();
				aaSeenProviderResolved = true;
			}

			if (aaSeenProvider == null || !aaSeenProvider.TryGetEnemyComposition(out var valueByActorType))
				return 0;

			long air = 0;
			foreach (var kv in valueByActorType)
				if (world.Map.Rules.Actors.TryGetValue(kv.Key, out var info) && info.HasTraitInfo<AircraftInfo>())
					air += kv.Value;

			return air;
		}

		// DEV row only (the decision log is off in release), written when the need changes: wanted (need), of those allowed past the doctrine hold, and held by it.
		// Read-only; no decision reads it.
		void AaSeenLog(int baseNeed, int need, int gain, int cost)
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Str("decision", "bb_aa_seen")
				.Str("owner", player.InternalName)
				.Long("seen_air_value", aaSeenValue)
				.Int("gain_pct", gain)
				.Int("unit_cost", cost)
				.Int("base_need", baseNeed)
				.Int("need", need)
				.Int("past_hold", AaSeenAirCA.PastHold(baseNeed, need))
				.Int("held", need - AaSeenAirCA.PastHold(baseNeed, need)));
#endif
		}
	}
}

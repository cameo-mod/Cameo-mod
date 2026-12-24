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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-REPUSH-01 (row guard_draft_sized_01): the standing draft of the home guard (predicted attack, protection request, ally defend, ally assist) stops when the",
			"guard covers the value the channel carries times the learned margin; the rest of the pool stays free. A core under attack now and the",
			"liveness response keep the full draft. Default off = every draftable unit on every pass.")]
		public readonly bool GuardDraftSized = false;

		[Desc("TEAM-REPUSH-01: prior of the learned margin over the carried value, in percent (guard.draft_margin_pct, 100-400).")]
		public readonly int GuardDraftMarginPercent = 150;

		[Desc("TEAM-REPUSH-01: the guard is always filled to this many units while a channel is live, also when the carried value is 0 or unknown. A safety floor, not learned.")]
		public readonly int GuardDraftMinUnits = 3;
	}

	// TEAM-REPUSH-01 (Orchestrator ruling on note b0594fcf): the take side. The release side waits for the guard_lend_why numbers.
	// Fog-honest: the carried values are the bot's own prediction, its own modules' requests and its allies' broadcasts; nothing of the enemy is read here.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateGuardDraft;
		IBotLearnedKnobs guardDraftKnobs;
		bool guardDraftKnobsLooked;
		readonly List<int> guardDraftValues = new();

		// The units left free count on the defend arbiter to take them on the first hit (ArbiterProtectOwn), so the row needs it.
		bool GuardDraftSizedOn => Info.GuardDraftSized && DefendArbiterOn && !ablateGuardDraft.Off(Player, AblationIds.GuardDraftSized01);

		int GuardDraftMargin()
		{
			if (!guardDraftKnobsLooked)
			{
				guardDraftKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				guardDraftKnobsLooked = true;
			}

			return RefineryLearn.Resolve(guardDraftKnobs, GuardDraftCA.MarginKnob, Info.GuardDraftMarginPercent, GuardDraftCA.MinMargin, GuardDraftCA.MaxMargin);
		}

		/// <summary>How many of the first <paramref name="toDraft"/> draftable units the guard takes on this pass; never more than <paramref name="toDraft"/>.</summary>
		int GuardDraftSized(PrepositionChannelCA channel, BotPredictedThreat? threat, BotProtectionRequest? carrier, SquadCA guard, List<UnitWposWrapper> draftable, int toDraft, bool atBase)
		{
			if (!GuardDraftSizedOn || toDraft <= 0)
				return toDraft;

			// The full draft stays for a core under attack now and for the liveness response (it has its own budget). The rally inside the base radius is no test here:
			// with a radius of 50-70 cells nearly every rally passes it (Orchestrator ruling 12-23). atBase goes to the DEV row only.
			var full = CoreUnderAttackNow || (guard != null && ReferenceEquals(guard, m13ResponseSquad));
			long held = 0;
			var guardUnits = 0;
			if (guard != null)
				foreach (var u in guard.Units)
				{
					held += UnitValue(u.Actor);
					guardUnits++;
				}

			long poolValue = 0;
			guardDraftValues.Clear();
			for (var i = 0; i < toDraft; i++)
			{
				var value = UnitValue(draftable[i].Actor);
				guardDraftValues.Add(value);
				poolValue += value;
			}

			// A predicted attack is every predicted group inside the preposition window, not only the selected one: an army in a column is several groups (the lend side sums them too, ArmyGuardSizedKeep).
			long carried = carrier.HasValue ? carrier.Value.Value : 0;
			if (threat.HasValue)
			{
				long groups = 0;
				if (threatPredictionProviders != null)
					foreach (var p in threatPredictionProviders)
						foreach (var t in p.PredictedThreats)
							if (t.EtaTicks <= Info.PrepositionMaxEtaTicks)
								groups += t.Value;

				carried = GuardDraftCA.ThreatCarried(threat.Value.Value, groups);
			}

			var ally = channel is PrepositionChannelCA.DefendAnswer or PrepositionChannelCA.AssistAnswer;
			var cap = GuardDraftCA.TargetCap(ally, held + poolValue);
			var need = GuardDraftCA.Need(carried, cap);
			var margin = GuardDraftMargin();
			var sized = full ? toDraft : GuardDraftCA.Units(guardDraftValues, held, guardUnits, need, margin, Info.GuardDraftMinUnits, cap);
			GuardDraftRow(channel, full, atBase, carried, cap, need, margin, held, guardUnits, toDraft, poolValue, sized);
			return sized;
		}

#if CAMEO_DEV_LOGGING
		int guardDraftRowTick = -300;
		int guardDraftRows;
#endif

		// DEV only: what the sized draft did, at most one row per 300 ticks and seat.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GuardDraftRow(PrepositionChannelCA channel, bool full, bool atBase, long carried, long cap, long need, int margin, long held, int guardUnits, int poolUnits, long poolValue, int sized)
		{
#if CAMEO_DEV_LOGGING
			var now = World.WorldTick;
			if (!DecisionLogOn || guardDraftRows >= 600 || now - guardDraftRowTick < 300)
				return;

			guardDraftRowTick = now;
			guardDraftRows++;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "guard_draft")
				.Str("channel", channel.ToString())
				.Int("full", full ? 1 : 0)
				.Int("rally_at_base", atBase ? 1 : 0)
				.Long("carried", carried)
				.Long("target_cap", cap)
				.Long("need", need)
				.Int("margin_pct", margin)
				.Long("guard_value", held)
				.Int("guard_units", guardUnits)
				.Int("draftable_units", poolUnits)
				.Long("draftable_value", poolValue)
				.Int("drafted", sized)
				.Int("left_free", poolUnits - sized));
#endif
		}
	}
}

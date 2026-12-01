#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors.
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	public class BotPersonalityControllerInfo : ConditionalTraitInfo
	{
		public readonly string[] Conditions =
		{
			"personality-rush",
			"personality-turtle",
			"personality-tech",
			"personality-expansion",
			"personality-steamroller",
			"personality-guerrilla"
		};

		public readonly string PersonalityPrefix = "personality-";

		[Desc("Bot type -> personality pins for league-harness exploiters (AI_DEEP_RESEARCH §6.2). " +
			"A pinned bot always draws its pole at enable time and ignores SetBotPersonality orders " +
			"for any other personality, so the A/B harness can expose candidate flaws deterministically.")]
		public readonly Dictionary<string, string> PinnedPersonalities = null;

		// Declares the runtime-granted `personality-*` conditions to the yaml linter (see
		// BotCounterDemandController), so their consumers stop reading as "not granted".
		[GrantedConditionReference]
		public IEnumerable<string> LinterConditions => Conditions;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			if (Conditions.Length == 0)
				throw new YamlException("Conditions must contain at least one personality.");

			if (Conditions.Any(c => !c.StartsWith(PersonalityPrefix, StringComparison.Ordinal)))
				throw new YamlException($"Every personality condition must start with '{PersonalityPrefix}'.");

			// A map may narrow Conditions (the Raid gate pins personality-rush), so a pin naming a personality the
			// controller doesn't offer is dead-but-legal config: TraitEnabled's lookup falls through to the random
			// offered draw. Fail loud only when NO pin matches — then every pin is a misconfiguration (the same
			// OfferedPersonalityArms rule 6ae83cae1 applied to PlanBanditBotModule's arm list, which threw first).
			ValidatePinnedPersonalities(Conditions, PersonalityPrefix, PinnedPersonalities);
		}

		internal static void ValidatePinnedPersonalities(string[] conditions, string prefix, Dictionary<string, string> pins)
		{
			if (pins == null || pins.Count == 0)
				return;

			var matches = pins.Count(kv =>
				conditions.Any(c => BotPersonalityController.PersonalityName(c, prefix) == kv.Value));
			if (matches == 0)
				throw new YamlException($"PinnedPersonalities has no entry ({string.Join(", ", pins.Values)}) with a matching personality-* condition.");
		}

		public override object Create(ActorInitializer init) { return new BotPersonalityController(init.Self, this); }
	}

	public class BotPersonalityController : ConditionalTrait<BotPersonalityControllerInfo>, IResolveOrder, OpenRA.Mods.CA.Traits.IBotCurrentPersonality
	{
		int personalityToken = Actor.InvalidConditionToken;
		string pinnedTo;

		public string CurrentPersonality { get; private set; } = "";

		public BotPersonalityController(Actor self, BotPersonalityControllerInfo info)
			: base(info) { }

		internal static string PinnedPersonality(Dictionary<string, string> pins, string botType)
		{
			if (botType == null || pins == null)
				return null;

			return pins.TryGetValue(botType, out var pinned) ? pinned : null;
		}

		string PinnedPersonality(Actor self)
		{
			if (pinnedTo == null)
			{
				var botType = self.Owner.IsBot ? self.Owner.BotType : null;
				pinnedTo = PinnedPersonality(Info.PinnedPersonalities, botType) ?? "";
			}

			return pinnedTo.Length > 0 ? pinnedTo : null;
		}

		protected override void TraitEnabled(Actor self)
		{
			var condition = ChooseInitialCondition(Info.Conditions, Info.PersonalityPrefix,
				PinnedPersonality(self), self.World.SharedRandom);
			personalityToken = self.GrantCondition(condition);
			CurrentPersonality = PersonalityName(condition, Info.PersonalityPrefix);
#if CAMEO_DEV_LOGGING
			LogPersonality(self, "initial");
#endif
		}

		// AR-2 (fleet orders 2026-10-04b): the draw is unconditional — every client consumes exactly
		// one SharedRandom draw at enable so the shared stream never depends on pin state. The bandit
		// pin must never be read here: it is host-side state (LocalRandom + a local learned file) and
		// reaches the world only as a synced SetBotPersonality order from the host's BotTick.
		internal static string ChooseInitialCondition(string[] conditions, string prefix, string pinned, MersenneTwister rng)
		{
			var drawn = conditions.Random(rng);
			if (pinned == null)
				return drawn;

			return conditions.FirstOrDefault(c => PersonalityName(c, prefix) == pinned) ?? drawn;
		}

		protected override void TraitDisabled(Actor self)
		{
			if (personalityToken != Actor.InvalidConditionToken)
				personalityToken = self.RevokeCondition(personalityToken);

			CurrentPersonality = "";
			pinnedTo = null;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled || order.OrderString != "SetBotPersonality" || string.IsNullOrEmpty(order.TargetString))
				return;

			if (PinnedPersonality(self) != null)
				return;

			var condition = Info.Conditions.FirstOrDefault(c => PersonalityName(c, Info.PersonalityPrefix) == order.TargetString);
			if (condition == null || PersonalityName(condition, Info.PersonalityPrefix) == CurrentPersonality)
				return;

			self.World.AddFrameEndTask(_ =>
			{
				if (IsTraitDisabled || PersonalityName(condition, Info.PersonalityPrefix) == CurrentPersonality)
					return;

				if (personalityToken != Actor.InvalidConditionToken)
					personalityToken = self.RevokeCondition(personalityToken);

				personalityToken = self.GrantCondition(condition);
				CurrentPersonality = PersonalityName(condition, Info.PersonalityPrefix);
#if CAMEO_DEV_LOGGING
				LogPersonality(self, "changed");
#endif
			});
		}

#if CAMEO_DEV_LOGGING
		void LogPersonality(Actor self, string reason)
		{
			var player = self.Owner;
			if (!player.IsBot || string.IsNullOrEmpty(CurrentPersonality))
				return;

			var personality = CurrentPersonality;
			var tick = self.World.WorldTick;
			var world = self.World;
			if (world.Players.Contains(player))
				WritePersonality(world, player, personality, reason, tick);
			else
				world.AddFrameEndTask(w => WritePersonality(w, player, personality, reason, tick));
		}

		static void WritePersonality(World world, Player player, string personality, string reason, int tick)
		{
			var index = Array.IndexOf(world.Players, player);
			if (index < 0 || string.IsNullOrEmpty(player.BotType))
				return;

			var number = 1;
			for (var i = 0; i < index; i++)
				if (world.Players[i].BotType == player.BotType)
					number++;

			var info = world.Map.Rules.Actors[SystemActors.Player].TraitInfos<IBotInfo>().FirstOrDefault(b => b.Type == player.BotType);
			var type = info == null ? "" : FluentProvider.GetMessage(info.Name);
			if (string.IsNullOrEmpty(type) || type == info?.Name || type == player.PlayerName && type.Contains('.'))
				type = $"{char.ToUpperInvariant(player.BotType[0])}{player.BotType[1..]} AI";

			var displayPersonality = char.ToUpperInvariant(personality[0]) + personality[1..];
			Log.Write("debug", $"{type} {number} (seat={player.InternalName}) is now playing as {displayPersonality} [personality={personality} reason={reason} tick={tick}]");
		}
#endif

		internal static string PersonalityName(string condition, string prefix)
		{
			return condition.StartsWith(prefix, StringComparison.Ordinal) ? condition[prefix.Length..] : "";
		}
	}
}

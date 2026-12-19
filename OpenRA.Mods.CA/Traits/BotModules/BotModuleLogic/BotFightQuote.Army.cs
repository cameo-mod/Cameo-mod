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

namespace OpenRA.Mods.CA.Traits
{
	// Extension of the publishing E1 trait. Never infer a typed mix from EnemyArmyTotal.
	// An implementation must bind the live census, shared roles and same-pass M3-a
	// observations before reporting success. No world actors or frame kept by readers.
	public interface IArmyQuoteSource : IBotEnemyStrengthEstimate
	{
		bool Generic { get; }
		bool TryArmyProjection(EnemyEstimateFrame frame, out ArmyProjection projection);
	}

	public readonly record struct ArmyObservedType(BotUnitProfile Profile, long Value);
	public readonly record struct ArmyBucket(long Seen, long Remembered, IReadOnlyList<ArmyObservedType> SeenTypes,
		IReadOnlyList<ArmyObservedType> RememberedTypes);

	public readonly record struct ArmyMember(uint Id, BotUnitProfile Profile, int RemainingHp, bool CanFire);

	public sealed record ArmyProjection(int Tick, ArmyBucket Mobile, ArmyBucket Static, long Unlocated,
		IReadOnlyList<ArmyMember> Live, IBotUnitRoles Roles, IReadOnlySet<string> Built);

	public sealed class ArmyRoleProfile
	{
		public long RemainingHp { get; internal set; }
		public int Providers { get; internal set; }
		public readonly Dictionary<string, double> DamagePerTick = new(StringComparer.Ordinal);
	}

	public static partial class BotFightQuote
	{
		public static int ProductionPercent(int raw, bool built) => built ? raw : Math.Max(100, raw);

		public sealed class ArmyExchange
		{
			readonly List<(BotUnitProfile Unit, double Count)> own = new();
			readonly List<(BotUnitProfile Unit, double Count)> enemy = new();
			readonly Dictionary<string, ArmyRoleProfile> roles = new(StringComparer.Ordinal);
			readonly ArmyPairCache cache;
			readonly int freeFire;
			readonly int unanswered;
			public IReadOnlyDictionary<string, ArmyRoleProfile> Roles => roles;
			public long LocatedValue { get; private set; }
			public long DiscardedValue { get; private set; }
			public long Unlocated { get; private set; }
			public BotCombatPredictor.Outcome Baseline { get; private set; }

			ArmyExchange(int freeFire, int unanswered)
			{
				this.freeFire = freeFire;
				this.unanswered = unanswered;
				cache = new ArmyPairCache(freeFire);
			}

			// Army-wide roll. Reconcile each winning bucket before trim, independent
			// of the unlocated scalar. A missing winning list fails closed.
			static bool AddBucket(ArmyBucket bucket, SortedDictionary<string, ArmyObservedType> mix)
			{
				var remaining = Math.Max(bucket.Seen, bucket.Remembered);
				var types = bucket.Seen >= bucket.Remembered ? bucket.SeenTypes : bucket.RememberedTypes;
				if (types == null || bucket.Seen < 0 || bucket.Remembered < 0)
					return false;

				foreach (var item in types)
				{
					var p = item.Profile;
					if (p == null || p.Hp <= 0 || p.Cost <= 0 || item.Value <= 0 || item.Value > remaining ||
						!mix.TryAdd(p.Name, item))
						return false;

					remaining -= item.Value;
				}

				return remaining == 0;
			}

			static double Trim(List<(BotUnitProfile Unit, double Count)> mix)
			{
				const int Limit = 12;
				if (mix.Count <= Limit)
					return 0;

				mix.Sort((a, b) =>
				{
					var value = (b.Count * b.Unit.Cost).CompareTo(a.Count * a.Unit.Cost);
					return value != 0 ? value : string.CompareOrdinal(a.Unit.Name, b.Unit.Name);
				});

				double discarded = 0;
				for (var i = Limit; i < mix.Count; i++)
					discarded += mix[i].Count * mix[i].Unit.Cost;
				mix.RemoveRange(Limit, mix.Count - Limit);
				return discarded;
			}

			public static bool TryCreate(ArmyProjection input, int tick, int freeFire, int unanswered, out ArmyExchange result)
			{
				result = null;
				if (input == null || input.Tick != tick || input.Live == null || input.Roles == null ||
					input.Built == null || input.Unlocated < 0 || freeFire < 0 || unanswered < 0)
					return false;

				var mix = new SortedDictionary<string, ArmyObservedType>(StringComparer.Ordinal);
				if (!AddBucket(input.Mobile, mix) || !AddBucket(input.Static, mix) ||
					Math.Max(input.Mobile.Seen, input.Mobile.Remembered) > long.MaxValue - Math.Max(input.Static.Seen, input.Static.Remembered))
					return false;

				var quote = new ArmyExchange(freeFire, unanswered) { Unlocated = input.Unlocated };
				foreach (var item in mix.Values)
				{
					quote.LocatedValue += item.Value;
					quote.enemy.Add((item.Profile, (double)item.Value / item.Profile.Cost));
				}

				if (quote.LocatedValue != EnemyAt(input.Mobile.Seen, input.Mobile.Remembered, input.Static.Seen, input.Static.Remembered, 0, 0))
					return false;

				quote.DiscardedValue = (long)Math.Round(Trim(quote.enemy));
				var counts = new SortedDictionary<string, (BotUnitProfile Unit, double Count)>(StringComparer.Ordinal);
				uint? previous = null;
				foreach (var member in input.Live)
				{
					var p = member.Profile;
					if (p == null || member.RemainingHp <= 0 || member.RemainingHp > p.Hp ||
						(previous.HasValue && member.Id <= previous.Value))
						return false;

					previous = member.Id;
					var role = input.Roles.PrimaryRoleOf(p.Name) ?? "unclassified";
					if (!quote.roles.TryGetValue(role, out var group))
						quote.roles.Add(role, group = new ArmyRoleProfile());
					group.RemainingHp += member.RemainingHp;
					if (input.Roles.ActorRoles.TryGetValue(p.Name, out var tags) &&
						(tags.Contains(BotUnitRole.Support) || tags.Contains(BotUnitRole.Transport) || tags.Contains(BotUnitRole.AirTransport)))
						group.Providers++;

					if (member.CanFire)
						foreach (var target in quote.enemy)
						{
							var key = target.Unit.Name;
							group.DamagePerTick[key] = group.DamagePerTick.GetValueOrDefault(key) + quote.cache.Of(p, target.Unit).Damage;
						}

					// Historical production mix and current field readiness are distinct.
					if (p.IsBuilding || p.Weapons.Length == 0 || p.Cost <= 0)
						continue;

					counts.TryGetValue(p.Name, out var current);
					counts[p.Name] = (p, current.Count + 1);
				}

				quote.own.AddRange(counts.Values);
				Trim(quote.own);
				quote.Baseline = BotCombatPredictor.EvaluateArmy(quote.own, quote.enemy, freeFire, quote.cache, unanswered);
				result = quote;
				return true;
			}

			public double Gain(BotUnitProfile candidate, int stepCost, int stepMax) =>
				BotCombatPredictor.Gain(candidate, own, enemy, Baseline.Net, stepCost, stepMax, freeFire, cache, unanswered);
		}
	}
}

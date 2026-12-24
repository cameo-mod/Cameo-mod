// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Size the local hit response by the visible deficit. Requires guard draft sizing and scoped release.")]
		public readonly bool LocalHitDraftSize = false;
	}

	public static partial class AblationIds
	{
		public const string LocalHitDraftSize01 = "local_hit_draft_size_01";
	}

	public static class LocalHitDraftCA
	{
		public static int Count(IReadOnlyList<int> values, long attack, long covered, int margin)
		{
			var need = DefendArbiterCA.Need(attack, covered, margin);
			var count = 0;
			while (need > 0 && count < values.Count)
				need -= System.Math.Max(0, values[count++]);

			return count;
		}

		public static bool Refresh(int drafted, bool attacker, bool scoped) => drafted > 0 || (attacker && scoped);

		public sealed class RepeatHits
		{
			// Oldest first, same-tick order follows the actor-ID sorted scan.
			readonly List<(uint Asset, int Tick)> recent = new(32);
			long nextTopUp;

			public int TopUp(uint asset, int now, int cooldown, int limit, int blindUnits)
			{
				var delay = System.Math.Max(1, cooldown);
				var repeat = false;
				for (var i = recent.Count - 1; i >= 0; i--)
				{
					var age = (long)now - recent[i].Tick;
					if (age > 2L * delay)
						recent.RemoveAt(i);
					else if (recent[i].Asset == asset)
					{
						repeat = age > 0;
						recent.RemoveAt(i);
					}
				}

				if (recent.Count == 32)
					recent.RemoveAt(0);
				recent.Add((asset, now));
				if (!repeat || now < nextTopUp)
					return 0;

				var count = System.Math.Min(limit, System.Math.Max(0, blindUnits));
				if (count > 0)
					nextTopUp = (long)now + delay;
				return count;
			}
		}

		public static int Blind(int available, int limit, bool guarded) =>
			guarded ? 0 : DefendArbiterCA.BlindDraft(available, limit);
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateLocalHit;
		readonly HashSet<uint> localHitArmed = new();
		bool LocalHitOn => Info.LocalHitDraftSize && GuardDraftSizedOn && GuardReleaseScopeOn
			&& !ablateLocalHit.Off(Player, AblationIds.LocalHitDraftSize01);

		readonly LocalHitDraftCA.RepeatHits localRepeats = new();

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LocalHitRow(long attack, long covered, int limit, int drafted, bool blind)
		{
			if (DiagnosticWriter != null)
				DiagnosticTeamEvent("local_hit", "attack=" + attack + " covered=" + covered + " limit=" + limit
					+ " drafted=" + drafted + " blind=" + blind, null);
		}

		int LocalHitLimit(Actor friendly, Actor attacker, SquadCA guard, List<UnitWposWrapper> pool, int limit, ref long covered, out long attack)
		{
			attack = 0;
			if (attacker != null)
				foreach (var enemy in defendAllyEnemyActors)
					attack += UnitValue(enemy);

			if (limit <= 0)
				return 0;

			var blind = attacker == null;
			if (!blind && (CoreUnderAttackNow || (friendly.Owner == Player && ArbiterIsCore(friendly))))
				return limit;

			if (guard != null && (guard.M13Response || ReferenceEquals(guard, m13ResponseSquad)))
				return blind ? 0 : limit;

			if (blind && (guard?.IsValid == true || TryGetProtectionRally(out _) || allyDefendOpen != null || allyAssistOpen != null))
				return 0;

			var at = friendly.CenterPosition;
			pool.Sort((a, b) =>
			{
				var d = (a.Actor.CenterPosition - at).HorizontalLengthSquared.CompareTo((b.Actor.CenterPosition - at).HorizontalLengthSquared);
				return d != 0 ? d : a.Actor.ActorID.CompareTo(b.Actor.ActorID);
			});

			if (attack <= 0)
				return LocalHitDraftCA.Blind(limit, Info.ArbiterBlindDraftUnits, guard?.IsValid == true);

			// A pool unit in the scan is a candidate, not an already committed defender.
			guardDraftValues.Clear();
			for (var i = 0; i < limit; i++)
			{
				var actor = pool[i].Actor;
				var value = UnitValue(actor);
				guardDraftValues.Add(value);
				if (localHitArmed.Contains(actor.ActorID))
					covered -= value;
			}

			// Count an incoming guard once, only for this asset. The scan already priced those on site.
			if (HasGuardReleaseScope(guard) && GuardReleaseAsset == friendly.Location)
				foreach (var u in guard.Units)
					if (u.Actor.IsInWorld && !u.Actor.IsDead && !localHitArmed.Contains(u.Actor.ActorID))
						covered += UnitValue(u.Actor);

			if (!DefendArbiterCA.Falls(attack, covered))
				return localRepeats.TopUp(friendly.ActorID, World.WorldTick, Info.DefendAllyCooldownTicks, limit, Info.ArbiterBlindDraftUnits);

			return LocalHitDraftCA.Count(guardDraftValues, attack, covered, GuardDraftMargin());
		}
	}
}

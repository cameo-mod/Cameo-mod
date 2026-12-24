#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>What a squad or pool group does about a shooter it cannot see. None = the shooter is seen, or the switch is off.</summary>
	public enum UnseenStep { None, Attack, Avoid, Join, Home, MarchOn }

	/// <summary>SMART-B2 part 1: the pure rules for a hit by an unseen shooter. No world access, no RNG. The constants are budgets and an order limit, not play values.</summary>
	public static class SquadFireUnseenCA
	{
		/// <summary>One stretch of unseen fire: the losses in it count together, a march is stopped at most once in it, and a scout is asked for this long.</summary>
		public const int WindowTicks = 1500;

		/// <summary>A unit this near the shot cell has looked there.</summary>
		public const int ArriveCells = 2;

		/// <summary>Places the scout is asked about at one time; a new hit this near an old place replaces it.</summary>
		public const int MaxPlaces = 4;
		public const int PlaceCells = 6;

		/// <summary>
		/// A known place (the shooter was seen when it fired) is attacked when the group is strong enough. Else the group goes home above the loss bar, and below it steps out:
		/// away from the known place, or toward the nearest own squad or defence. A march is stopped once per window; after that only the loss bar ends it.
		/// </summary>
		public static UnseenStep Choose(bool placeKnown, bool strongEnough, bool friendKnown, int lossPercent, int homePercent, bool marching, bool marchStopped)
		{
			var home = lossPercent > homePercent;
			if (marching && marchStopped)
				return home ? UnseenStep.Home : UnseenStep.MarchOn;

			if (placeKnown && strongEnough)
				return UnseenStep.Attack;

			if (home)
				return UnseenStep.Home;

			if (placeKnown)
				return UnseenStep.Avoid;

			return friendKnown ? UnseenStep.Join : marching ? UnseenStep.MarchOn : UnseenStep.Home;
		}

		/// <summary>True when this decision can use a friend and none was looked for in vain within the cooldown. The search reads every own armed actor.</summary>
		public static bool LooksForFriend(bool marchStopped, int lossPercent, int homePercent, int aloneTick, int now, int cooldown) =>
			!marchStopped && lossPercent <= homePercent && (aloneTick < 0 || now - aloneTick >= cooldown);

		/// <summary>The value of a living unit by the health it has.</summary>
		public static long HealthValue(int value, int health, int maxHealth) =>
			maxHealth <= 0 || health >= maxHealth ? value : (long)value * (health < 0 ? 0 : health) / maxHealth;

		public static int LossPercent(long lost, long total) => total <= 0 ? 0 : (int)(lost * 100 / total);

		/// <summary>The nearest of these cells that is farther away than <paramref name="beyond"/> cells, so a group that already stands with one friend goes to the next.</summary>
		public static CPos? NearestBeyond(CPos from, IReadOnlyList<CPos> cells, int beyond)
		{
			CPos? best = null;
			var nearest = int.MaxValue;
			for (var i = 0; i < cells.Count; i++)
			{
				var distance = (cells[i] - from).LengthSquared;
				if (distance <= beyond * beyond || distance >= nearest)
					continue;

				nearest = distance;
				best = cells[i];
			}

			return best;
		}

		/// <summary>True when a unit that finished its order has done the step: it looked at the shot cell, is out of the shooter's range, or stands with the friend.
		/// On a march one order out is enough.</summary>
		public static bool Done(UnseenStep step, CPos at, CPos? place, int reach, bool marching)
		{
			if (place is not CPos cell)
				return false;

			var distance = (cell - at).LengthSquared;
			return step switch
			{
				UnseenStep.Attack => distance <= ArriveCells * ArriveCells,
				UnseenStep.Avoid => marching || distance > reach * reach,
				UnseenStep.Join => marching || distance <= reach * reach,
				_ => false,
			};
		}
	}
}

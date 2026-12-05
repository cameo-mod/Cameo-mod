#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// UBA-SQUAD-01 S3 (design 01 9a8956e1, switch SquadLeaseMembership): squad membership drives the unit lease. A unit
	/// that enters its first squad is claimed at once, a unit that leaves its last squad is released at once; a move
	/// between squads written add-then-remove keeps the lease. Engine-free: the claim and the release are callbacks.
	/// A refused claim does not keep the unit out of the squad list (a list write cannot fail): the unit is noted and the
	/// manager's heartbeat hands it off, exactly as before S3. The heartbeat stays the safety net and reports here what
	/// it still had to do, so a write that went round the door is counted (<see cref="Bypass"/>).
	/// </summary>
	public sealed class SquadLeaseDoor<TKey>
	{
		readonly HashSet<TKey> claimed;
		readonly HashSet<TKey> refused = new();
		readonly Func<TKey, bool> claim;
		readonly Action<TKey> release;

		/// <param name="claimed">The manager's set of units it holds a squad lease on. Shared: the heartbeat and the older release sites write it too.</param>
		/// <param name="claim">Claims or renews the squad lease. False = another owner holds the unit, or it is gone.</param>
		/// <param name="release">Ends the squad lease.</param>
		public SquadLeaseDoor(HashSet<TKey> claimed, Func<TKey, bool> claim, Action<TKey> release)
		{
			this.claimed = claimed;
			this.claim = claim;
			this.release = release;
		}

		/// <summary>Units claimed when they entered a squad.</summary>
		public int Claims { get; private set; }

		/// <summary>Units that entered a squad while another owner held them (or gone units). They wait for the heartbeat.</summary>
		public int Refused { get; private set; }

		/// <summary>Units released when they left their last squad.</summary>
		public int Releases { get; private set; }

		/// <summary>Heartbeat claims of a unit the door had refused: the other owner let go in between.</summary>
		public int LateClaims { get; private set; }

		/// <summary>Heartbeat claims and releases the door should have made and did not: a membership write that went round it. 0 = the door saw everything.</summary>
		public int Bypass { get; private set; }

		public int RefusedNow => refused.Count;

		/// <summary>The unit entered its first squad.</summary>
		public void Entered(TKey key)
		{
			if (claim(key))
			{
				refused.Remove(key);
				claimed.Add(key);
				Claims++;
			}
			else
			{
				refused.Add(key);
				Refused++;
			}
		}

		/// <summary>The unit left its last squad.</summary>
		public void Left(TKey key)
		{
			refused.Remove(key);
			if (!claimed.Remove(key))
				return;

			release(key);
			Releases++;
		}

		/// <summary>The heartbeat claimed (or renewed) a squad member. Call BEFORE it is added to the claimed set.</summary>
		public void HeartbeatClaimed(TKey key)
		{
			if (claimed.Contains(key))
				return;

			if (refused.Remove(key))
				LateClaims++;
			else
				Bypass++;
		}

		/// <summary>The heartbeat handed a member off (its claim was refused): the unit is no longer waiting.</summary>
		public void HeartbeatHandedOff(TKey key) => refused.Remove(key);

		/// <summary>The heartbeat released a unit that is in no squad any more and that the door never saw leave.</summary>
		public void HeartbeatReleased() => Bypass++;

		public string CountersDetail() =>
			$"door_claims={Claims};door_refused={Refused};door_releases={Releases};door_late={LateClaims};door_bypass={Bypass};door_refused_now={RefusedNow}";
	}
}

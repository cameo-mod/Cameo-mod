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
	/// manager's heartbeat hands it off, exactly as before S3. With squad_door_refused_removes on, the refusing list drops the unit at the
	/// end of its write and the manager's RemovedByRefusal finishes the hand-off there (M2-e S3). The heartbeat stays the safety net and reports here what
	/// it still had to do, so a write that went round the door is counted (<see cref="Bypass"/>).
	/// A move between squads that the squad code writes remove-then-add (a split, a pick for another squad) runs inside
	/// <see cref="Move"/>: the exit is held until the move ends and an entry in between cancels it, so the lease is
	/// neither released nor claimed again and its token stays the same.
	/// </summary>
	public sealed class SquadLeaseDoor<TKey>
	{
		readonly HashSet<TKey> claimed;
		readonly HashSet<TKey> refused = new();
		readonly Func<TKey, bool> claim;
		readonly Action<TKey> release;
		readonly Func<TKey, bool> began;
		readonly Func<bool> removeRefused;
		readonly Func<TKey, bool> drainKeep;

		// Exits held by an open move, in the order they happened (a release order that follows the writes, not a hash order).
		readonly List<TKey> moveExits = new();
		readonly HashSet<TKey> moveHeld = new();
		int moveDepth;

		/// <param name="claimed">The manager's set of units it holds a squad lease on. Shared: the heartbeat and the older release sites write it too.</param>
		/// <param name="claim">Claims or renews the squad lease. False = another owner holds the unit, or it is gone.</param>
		/// <param name="release">Ends the squad lease.</param>
		/// <param name="began">UBA-LEASE-MIGRATE: a unit moved to another squad inside one move and kept its lease; this begins a new mission under it and says whether it did
		/// (null = nothing is called, as before). A refusal ends the old lease and the unit is claimed afresh (new token), so the old squad's queued orders are stale all the same.</param>
		/// <param name="drainKeep">M2-e S3b-1: true for a unit whose leaving was a drain keep (its squad lease was renewed to the drain window first).
		/// Such a unit's lease is not released here: it expires on its own inside the window. Null or false = released as before.</param>
		public SquadLeaseDoor(HashSet<TKey> claimed, Func<TKey, bool> claim, Action<TKey> release, Func<TKey, bool> began = null, Func<bool> removeRefused = null, Func<TKey, bool> drainKeep = null)
		{
			this.claimed = claimed;
			this.claim = claim;
			this.release = release;
			this.began = began;
			this.removeRefused = removeRefused;
			this.drainKeep = drainKeep;
		}

		/// <summary>Units claimed when they entered a squad.</summary>
		public int Claims { get; private set; }

		/// <summary>Units that entered a squad while another owner held them (or gone units). They wait for the heartbeat.</summary>
		public int Refused { get; private set; }

		/// <summary>Units released when they left their last squad.</summary>
		public int Releases { get; private set; }

		/// <summary>M2-e S3b-1: units that left their last squad on a drain keep (lease kept to expire inside the window, not released).</summary>
		public int DrainKept { get; private set; }

		/// <summary>Heartbeat claims of a unit the door had refused: the other owner let go in between.</summary>
		public int LateClaims { get; private set; }

		/// <summary>Heartbeat claims and releases the door should have made and did not: a membership write that went round it. 0 = the door saw everything.</summary>
		public int Bypass { get; private set; }

		/// <summary>Units that left a squad and entered one again inside one move: the lease and its token were kept.</summary>
		public int Moves { get; private set; }

		public int RefusedNow => refused.Count;

		/// <summary>
		/// One membership move: until the returned scope is disposed, a unit that leaves its last squad keeps its lease, and
		/// if it enters a squad again before the end nothing reaches the registry. What is still out at the end is
		/// released then. Scopes nest; only the outermost end releases. A null door (switch off) gives a scope that does nothing.
		/// </summary>
		public static MoveScope Move(SquadLeaseDoor<TKey> door)
		{
			if (door != null)
				door.moveDepth++;

			return new MoveScope(door);
		}

		public readonly struct MoveScope : IDisposable
		{
			readonly SquadLeaseDoor<TKey> door;
			internal MoveScope(SquadLeaseDoor<TKey> door) { this.door = door; }
			public void Dispose() => door?.EndMove();
		}

		void EndMove()
		{
			if (--moveDepth > 0)
				return;

			moveDepth = 0;
			foreach (var key in moveExits)
				if (moveHeld.Remove(key) && claimed.Remove(key))
				{
					release(key);
					Releases++;
				}

			moveExits.Clear();
			moveHeld.Clear();
		}

		/// <summary>The unit entered its first squad (no container named: a refusal cannot take it out of a list).</summary>
		public void Entered(TKey key) => Entered(key, null);

		/// <summary>
		/// The unit entered its first squad, in <paramref name="container"/>. A refused claim asks that container to drop the unit at the end of
		/// its write, when the restraint row is on (M2-e S3); otherwise the unit waits for the heartbeat, as before.
		/// </summary>
		public void Entered(TKey key, ISquadMemberContainer<TKey> container)
		{
			// Back in a squad within the same move: the lease it holds stands, untouched.
			if (moveHeld.Remove(key) && claimed.Contains(key))
			{
				if (began == null || began(key))
				{
					Moves++;
					return;
				}

				// The registry refused the new mission: the old lease must not go on carrying it. End it and claim again below (a new lease, a new token).
				claimed.Remove(key);
				release(key);
				Releases++;
			}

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

				// M2-e S3 (restraint row squad_door_refused_removes): the refusing container drops the unit at the end of its write.
				if (container != null && removeRefused != null && removeRefused())
					container.DeferRemoval(key);
			}
		}

		/// <summary>The unit left its last squad.</summary>
		public void Left(TKey key)
		{
			refused.Remove(key);
			if (moveDepth > 0)
			{
				if (claimed.Contains(key) && moveHeld.Add(key))
					moveExits.Add(key);

				return;
			}

			if (!claimed.Remove(key))
				return;

			// M2-e S3b-1: a drain keep leaves the lease to expire on its own inside the window (renewed to it before the removal).
			if (drainKeep != null && drainKeep(key))
			{
				DrainKept++;
				return;
			}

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
			$"door_claims={Claims};door_refused={Refused};door_releases={Releases};door_late={LateClaims};door_bypass={Bypass};door_moves={Moves};door_refused_now={RefusedNow}";
	}

	/// <summary>
	/// UBA-SQUAD-01 S3: the door of one squad manager bound to its lease registry. The registry is not kept: it is resolved
	/// for each call (<paramref name="resolve"/> answers null while the door is closed: switch ablated, no registry), and a
	/// claim or release the door makes on its own, outside an Entered/Left call (the releases at the end of a
	/// <see cref="SquadLeaseDoor{TKey}.Move"/>), resolves it again at that moment. Engine-free, so a test drives the
	/// same class the manager uses.
	/// </summary>
	public sealed class SquadLeaseAdapter<TKey, TRegistry>
		where TRegistry : class
	{
		public readonly SquadLeaseDoor<TKey> Door;
		readonly Func<TRegistry> resolve;
		readonly Func<TRegistry, TKey, bool> claim;
		readonly Action<TRegistry, TKey> release;
		readonly Func<TRegistry, TKey, bool> begin;

		// The registry of the Entered/Left call that is running, so one list write resolves it once. Null between calls.
		TRegistry current;

		public SquadLeaseAdapter(HashSet<TKey> claimed, Func<TRegistry> resolve, Func<TRegistry, TKey, bool> claim, Action<TRegistry, TKey> release, Func<TRegistry, TKey, bool> begin = null, Func<bool> removeRefused = null, Func<TKey, bool> drainKeep = null)
		{
			this.resolve = resolve;
			this.claim = claim;
			this.release = release;
			this.begin = begin;
			Door = new SquadLeaseDoor<TKey>(claimed, Claim, Release, begin == null ? null : Begin, removeRefused, drainKeep);
		}

		/// <summary>For the membership book: the unit entered its first squad. No effect while the door is closed.</summary>
		public void Entered(TKey key) => Entered(key, null);

		/// <summary>For the membership book: the unit entered its first squad, in <paramref name="container"/> (M2-e S3). No effect while the door is closed.</summary>
		public void Entered(TKey key, ISquadMemberContainer<TKey> container)
		{
			var registry = resolve();
			if (registry == null)
				return;

			var outer = current;
			current = registry;
			try
			{
				Door.Entered(key, container);
			}
			finally
			{
				current = outer;
			}
		}

		/// <summary>For the membership book: the unit left its last squad. No effect while the door is closed.</summary>
		public void Left(TKey key)
		{
			var registry = resolve();
			if (registry == null)
				return;

			var outer = current;
			current = registry;
			try
			{
				Door.Left(key);
			}
			finally
			{
				current = outer;
			}
		}

		bool Claim(TKey key)
		{
			var registry = current ?? resolve();
			return registry != null && claim(registry, key);
		}

		// A unit that moved between squads inside one move (UBA-LEASE-MIGRATE): runs inside Entered, so the registry of that call is used.
		bool Begin(TKey key)
		{
			var registry = current ?? resolve();
			return registry != null && begin(registry, key);
		}

		// Also reached with no call running (a move ended with a unit still out): the registry is resolved here, then.
		// No registry any more = nothing is held there, so there is nothing to release.
		void Release(TKey key)
		{
			var registry = current ?? resolve();
			if (registry != null)
				release(registry, key);
		}
	}
}

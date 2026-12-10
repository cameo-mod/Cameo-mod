#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// PERF-AURA-02. The grant/revoke bookkeeping of one actor's gate, without engine types so it can be tested:
	/// the condition is granted at most once at a time (no stacking), revoked with the token it was granted with,
	/// and a repeated state report changes nothing. Apply runs in the caller's step, never deferred, so the aura
	/// is switched in the same tick the demand changed.
	/// </summary>
	public sealed class DemandConditionToggle
	{
		readonly Func<int> grant;
		readonly Action<int> revoke;
		int token;

		public DemandConditionToggle(Func<int> grant, Action<int> revoke)
		{
			this.grant = grant;
			this.revoke = revoke;
		}

		public bool Granted { get; private set; }

		public void Apply(bool on)
		{
			if (on && !Granted)
			{
				token = grant();
				Granted = true;
			}
			else if (!on && Granted)
			{
				Granted = false;
				revoke(token);
				token = 0;
			}
		}
	}

	/// <summary>
	/// PERF-AURA-02. Pure bookkeeping, no engine types: which (player, upgrade) pairs currently demand the
	/// EnemyProximity aura. Demanded is true while at least one pair is active. Set is idempotent, so a tech
	/// tree that re-announces an unchanged state changes nothing.
	/// </summary>
	public sealed class EnemyProximityDemandCore
	{
		readonly HashSet<(uint Owner, string Key)> active = [];

		public int ActiveCount => active.Count;
		public bool Demanded => active.Count > 0;

		/// <summary>Marks a pair active or inactive. Returns true when Demanded flipped.</summary>
		public bool Set(uint owner, string key, bool available)
		{
			var before = active.Count > 0;
			if (available)
				active.Add((owner, key));
			else
				active.Remove((owner, key));

			return before != (active.Count > 0);
		}
	}

	/// <summary>Told when the demand for the EnemyProximity aura starts or stops (and once at registration).</summary>
	public interface IEnemyProximityDemandListener
	{
		void DemandChanged(bool demanded);
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Attach to the World actor. Counts the (player, upgrade) pairs reported by EnemyProximityUpgradeWatcher on the",
		"player actors and tells every GrantConditionOnEnemyProximityDemand when the count leaves or reaches zero.",
		"The EnemyProximity aura (PhysicalStateAura) feeds only upgrade-unlocked mechanics, so it runs only while demanded.")]
	public sealed class EnemyProximityDemandInfo : TraitInfo
	{
		[Desc("Most listeners told about a demand flip per tick. Every unit and defence is a listener (about 990 in a",
			"6v6), and each aura it switches registers or retires a proximity trigger and its bin scan, so telling all of",
			"them in one tick is a lag spike. 0 = tell every listener in the flip tick (the original PERF-AURA-02",
			"behaviour); N > 0 = the listeners are told N per tick in registration order, so 1000 listeners at 6 per tick",
			"take 167 ticks. Registration order is the same on every client.")]
		public readonly int FlipBatchPerTick = 0;

		public override object Create(ActorInitializer init) { return new EnemyProximityDemand(FlipBatchPerTick); }
	}

	public sealed class EnemyProximityDemand : ITick
	{
		readonly EnemyProximityDemandCore core = new();
		readonly int flipBatchPerTick;

		// Registration order, so the grant order is the same on every client. The set is only a membership test, never iterated.
		readonly List<IEnemyProximityDemandListener> listeners = [];
		readonly HashSet<IEnemyProximityDemandListener> registered = [];

		// The state each listener was last told. A staggered flip delivers the target to the listeners that differ from it.
		readonly Dictionary<IEnemyProximityDemandListener, bool> told = [];

		// Listeners still to be told the current target, in registration order (a staggered flip only).
		readonly Queue<IEnemyProximityDemandListener> pending = new();

		public EnemyProximityDemand(int flipBatchPerTick = 0)
		{
			this.flipBatchPerTick = Math.Max(0, flipBatchPerTick);
		}

		public bool Demanded => core.Demanded;
		public int ActiveCount => core.ActiveCount;
		public int ListenerCount => listeners.Count;

		/// <summary>Listeners that still have to be told the current demand (0 unless a staggered flip is under way).</summary>
		public int PendingCount => pending.Count;

		/// <summary>Adds the listener and tells it the current state at once (also during a staggered flip).</summary>
		public void Register(IEnemyProximityDemandListener listener)
		{
			if (!registered.Add(listener))
				return;

			listeners.Add(listener);
			told[listener] = core.Demanded;
			listener.DemandChanged(core.Demanded);
		}

		public void Unregister(IEnemyProximityDemandListener listener)
		{
			if (registered.Remove(listener))
			{
				listeners.Remove(listener);
				told.Remove(listener);
			}
		}

		/// <summary>Called by the player watchers when an upgrade prerequisite becomes available or unavailable.</summary>
		public void SetUpgrade(uint owner, string key, bool available)
		{
			if (!core.Set(owner, key, available))
				return;

			var demanded = core.Demanded;
			if (flipBatchPerTick <= 0)
			{
				// Snapshot: a condition change may dispose an actor, which unregisters its listener. Skip any listener that left.
				foreach (var listener in listeners.ToArray())
				{
					if (!registered.Contains(listener))
						continue;

					told[listener] = demanded;
					listener.DemandChanged(demanded);
				}

				return;
			}

			// Staggered: queue every listener that has not been told this state yet, in registration order. A reversal
			// during a ramp drops the listeners the earlier direction never reached, because they already hold the new state.
			pending.Clear();
			foreach (var listener in listeners)
				if (told[listener] != demanded)
					pending.Enqueue(listener);
		}

		void ITick.Tick(Actor self)
		{
			Step();
		}

		/// <summary>Tells up to the batch size of queued listeners the current demand. The world tick calls this once per tick.</summary>
		public void Step()
		{
			var delivered = 0;
			var demanded = core.Demanded;

			// A condition change may dispose an actor, which unregisters its listener, so check membership at the time of the call.
			while (delivered < flipBatchPerTick && pending.Count > 0)
			{
				var listener = pending.Dequeue();
				if (!registered.Contains(listener) || told[listener] == demanded)
					continue;

				told[listener] = demanded;
				listener.DemandChanged(demanded);
				delivered++;
			}
		}
	}
}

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
		public override object Create(ActorInitializer init) { return new EnemyProximityDemand(); }
	}

	public sealed class EnemyProximityDemand
	{
		readonly EnemyProximityDemandCore core = new();

		// Registration order, so the grant order is the same on every client. The set is only a membership test, never iterated.
		readonly List<IEnemyProximityDemandListener> listeners = [];
		readonly HashSet<IEnemyProximityDemandListener> registered = [];

		public bool Demanded => core.Demanded;
		public int ActiveCount => core.ActiveCount;
		public int ListenerCount => listeners.Count;

		/// <summary>Adds the listener and tells it the current state at once.</summary>
		public void Register(IEnemyProximityDemandListener listener)
		{
			if (!registered.Add(listener))
				return;

			listeners.Add(listener);
			listener.DemandChanged(core.Demanded);
		}

		public void Unregister(IEnemyProximityDemandListener listener)
		{
			if (registered.Remove(listener))
				listeners.Remove(listener);
		}

		/// <summary>Called by the player watchers when an upgrade prerequisite becomes available or unavailable.</summary>
		public void SetUpgrade(uint owner, string key, bool available)
		{
			if (!core.Set(owner, key, available))
				return;

			// Snapshot: a condition change may dispose an actor, which unregisters its listener. Skip any listener that left.
			var demanded = core.Demanded;
			foreach (var listener in listeners.ToArray())
				if (registered.Contains(listener))
					listener.DemandChanged(demanded);
		}
	}
}

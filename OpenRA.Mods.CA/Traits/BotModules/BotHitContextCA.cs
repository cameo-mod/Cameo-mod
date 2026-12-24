#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// Single simulation thread. ModularBot restores the previous context in a finally block,
	// including nested deliveries. A default/absent hit has no tick and no victim.
	public static class BotHitContextCA
	{
		public readonly struct Snapshot
		{
			public readonly int HitTick;
			public readonly uint VictimId;

			public Snapshot(int hitTick, uint victimId)
			{
				HitTick = hitTick;
				VictimId = victimId;
			}
		}

		public static Snapshot Current = new(-1, 0);
	}
}

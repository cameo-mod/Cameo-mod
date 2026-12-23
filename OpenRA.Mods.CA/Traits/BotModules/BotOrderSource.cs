#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Diagnostics;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PRESSURE-C4 P4 (PRESSURE_C4_DESIGN_01, Fable C3/C4): WHICH play or squad state emitted a bot order, for the DEV decision log only.
	/// BotIssuer names the module instance; this names the sub-source inside it. It is deliberately separate from the IssueAs scope of <see cref="BotIssuer"/>:
	/// lease verdicts compare TypeOf(issuer), so a play name there would change behaviour. NOTHING in a decision reads this class: it is log data.
	/// Enter/Exit/Reset are [Conditional("CAMEO_DEV_LOGGING")], so a release build contains no call to them. In a DEV build a scope is two array stores
	/// (the source is a literal, the detail an existing reference, the code an int): no allocation per tick; strings are built only by <see cref="Describe"/> on a row write.
	/// The stack is empty after every bot tick (ModularBot resets it before each module call and pins the depth).
	/// </summary>
	public static class BotOrderSource
	{
		const int Capacity = 8;
		static readonly string[] Sources = new string[Capacity];
		static readonly object[] Details = new object[Capacity];
		static readonly int[] Codes = new int[Capacity];
		static readonly int[] Tiers = new int[Capacity];
		static int depth; // bot ticks run one after another on the host thread (Sync.RunUnsynced), so one static stack is enough; a parallel bot tick would need a per-bot stack

		/// <summary>Scopes entered and not yet exited (test and pin hook; 0 after every tick).</summary>
		public static int Depth => depth;

		/// <summary>True while a source scope is open.</summary>
		public static bool Active => depth > 0;

		/// <param name="source">A literal ("squad", "play").</param>
		/// <param name="detail">An existing object (a state instance) or string (a play id); only its type name or value is read, on a row write.</param>
		/// <param name="code">A small int the describer formats (the squad type).</param>
		/// <param name="tier">The target tier the squad last picked by (-1 = none); formatted on a row write.</param>
		[Conditional("CAMEO_DEV_LOGGING")]
		public static void Enter(string source, object detail = null, int code = 0, int tier = -1)
		{
			if (depth < Capacity)
			{
				Sources[depth] = source;
				Details[depth] = detail is string ? detail : detail?.GetType(); // the Type, not the instance: a closed scope keeps no state object alive
				Codes[depth] = code;
				Tiers[depth] = tier;
			}

			depth++;
		}

		[Conditional("CAMEO_DEV_LOGGING")]
		public static void Exit()
		{
			if (depth > 0)
				depth--;
		}

		[Conditional("CAMEO_DEV_LOGGING")]
		public static void Reset() => depth = 0;

		/// <summary>The innermost open scope as an allocation-free key part: (source, detail reference or type, code). False = no scope.</summary>
		public static bool TryKey(out string source, out object detailKey, out int code, out int tier)
		{
			if (depth <= 0 || depth > Capacity)
			{
				source = null;
				detailKey = null;
				code = 0;
				tier = -1;
				return false;
			}

			var i = depth - 1;
			source = Sources[i];
			var detail = Details[i];
			detailKey = detail;
			code = Codes[i];
			tier = Tiers[i];
			return true;
		}

		/// <summary>The text of the innermost scope (allocates; for a row write only): source/detail, e.g. "squad/Harass/GroundUnitsAttackMoveStateCA" or "play/tank_sneak".</summary>
		public static string Describe(string source, object detailKey, int code, string codeName)
		{
			var detail = detailKey as string ?? (detailKey as System.Type)?.Name;
			return string.Concat(source, codeName != null ? "/" + codeName : string.Empty, detail != null ? "/" + detail : string.Empty);
		}
	}

#if CAMEO_DEV_LOGGING
	// Read only while formatting a budgeted issuer_join_v1 request row.
	internal static class IssuerJoinLog
	{
		internal static string DescribeSource(OpenRA.Mods.CA.Traits.BotModules.Squads.SquadCA squad) =>
			BotOrderSource.TryKey(out var tag, out var detail, out var code, out _)
				? BotOrderSource.Describe(tag, detail, code, squad?.Type.ToString()) : "unknown";
	}
#endif
}

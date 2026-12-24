#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Globalization;
using System.Text;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-DECISION-LOG-01 schema v1. Observation only: no order, sync, random draw or bot decision
	/// may depend on anything in this file. With the log off (the default in every build) the null sink is kept, so nothing is built or written; the host's Settings checkbox turns it on (BDL-COMPLETE-01).
	/// </summary>
	public static class BotDecisionLogSchema
	{
		public const int Version = 1;

		/// <summary>Periodic state dump interval in world ticks (state is also dumped on a module's own change notices).</summary>
		public const int StatePeriodTicks = 300;
	}

	/// <summary>
	/// The generic per-module interface. A bot module implements it once and the sink calls it; the module never
	/// knows whether a file is being written. Every method runs only when the sink is enabled.
	/// </summary>
	public interface IBotDecisionSource
	{
		/// <summary>Readable module id written into every record of this module (for example "mcv_expansion").</summary>
		string ModuleId { get; }

		/// <summary>Emit one "switch" record per configuration switch this module reads, with its current value.</summary>
		void DescribeSwitches(IBotDecisionSink sink, int tick);

		/// <summary>Emit this module's current state. Called every <see cref="BotDecisionLogSchema.StatePeriodTicks"/> ticks.</summary>
		void DescribeState(IBotDecisionSink sink, int tick);
	}

	/// <summary>
	/// BDL-ALL-01: optional per-module state hook. A bot module (IBotTick) that implements it adds its own fields to the line the bot writes
	/// for it every 300 ticks while the decision log runs. Observation only: read fields, never resolve a latch or change state.
	/// </summary>
	public interface IBotModuleStateLog
	{
		void DescribeModuleState(BotDecisionLine line);
	}

	/// <summary>The sink the simulation talks to. Callers check <see cref="Enabled"/> before building any line.</summary>
	public interface IBotDecisionSink
	{
		bool Enabled { get; }

		/// <summary>Register a module. Registration order is the order of its records within a dump.</summary>
		void Register(IBotDecisionSource source);

		/// <summary>Write one finished line. The line's tick is its own field.</summary>
		void Commit(BotDecisionLine line);
	}

	/// <summary>The default (log off): nothing is registered, nothing is written.</summary>
	public sealed class NullBotDecisionSink : IBotDecisionSink
	{
		public static readonly NullBotDecisionSink Instance = new();

		NullBotDecisionSink() { }

		public bool Enabled => false;
		public void Register(IBotDecisionSource source) { }
		public void Commit(BotDecisionLine line) { }
	}

	/// <summary>
	/// Builds one JSON object on a single line. Keys are readable names; values are strings, ints, longs or bools.
	/// The first three keys are always v (schema), kind and t (tick), then module.
	/// </summary>
	public sealed class BotDecisionLine
	{
		readonly StringBuilder builder = new();
		public int Tick { get; }
#if CAMEO_DEV_LOGGING
		public string SortieKind { get; private set; }

		public BotDecisionLine Sortie(string topic)
		{
			SortieKind = topic;
			return Str("topic", topic);
		}
#endif

		BotDecisionLine(string kind, int tick, string module)
		{
			Tick = tick;
			builder.Append('{');
			Int("v", BotDecisionLogSchema.Version);
			Str("kind", kind);
			Int("t", tick);
			Str("module", module ?? string.Empty);
		}

		/// <summary>Start a record. kind is a readable word such as header, switch, seat, state or decision.</summary>
		public static BotDecisionLine Begin(string kind, int tick, string module = null)
		{
			ArgumentException.ThrowIfNullOrEmpty(kind);
			return new BotDecisionLine(kind, tick, module);
		}

		public BotDecisionLine Str(string key, string value)
		{
			Key(key);
			if (value == null)
				builder.Append("null");
			else
			{
				builder.Append('"');
				AppendEscaped(builder, value);
				builder.Append('"');
			}

			return this;
		}

		public BotDecisionLine Int(string key, int value)
		{
			Key(key);
			builder.Append(value.ToString(CultureInfo.InvariantCulture));
			return this;
		}

		public BotDecisionLine Long(string key, long value)
		{
			Key(key);
			builder.Append(value.ToString(CultureInfo.InvariantCulture));
			return this;
		}

		public BotDecisionLine Bool(string key, bool value)
		{
			Key(key);
			builder.Append(value ? "true" : "false");
			return this;
		}

		/// <summary>The finished record, without a trailing newline.</summary>
		public string Build()
		{
			return builder.ToString() + "}";
		}

		/// <summary>BDL-ALL-02: the line as the sink writes it, with the sink's running line number last ("seq"), so a reader sees gaps and order.</summary>
		public string Build(long seq)
		{
			// BDL-HARDEN-02: non-mutating, so a line can be built again (the final snapshot re-commits cached rows). Same text as before.
			return builder.ToString() + ",\"seq\":" + seq.ToString(CultureInfo.InvariantCulture) + "}";
		}

#if CAMEO_DEV_LOGGING
		// Copy chunks directly. Cached rows must remain reusable for the final snapshot.
		public void AppendTo(StringBuilder destination, long seq)
		{
			destination.Append(builder).Append(",\"seq\":");
			destination.Append(CultureInfo.InvariantCulture, $"{seq}").Append('}');
		}
#endif

		void Key(string key)
		{
			ArgumentException.ThrowIfNullOrEmpty(key);
			if (builder[^1] != '{')
				builder.Append(',');
			builder.Append('"');
			AppendEscaped(builder, key);
			builder.Append("\":");
		}

		static void AppendEscaped(StringBuilder target, string text)
		{
			foreach (var c in text)
			{
				switch (c)
				{
					case '"': target.Append("\\\""); break;
					case '\\': target.Append("\\\\"); break;
					case '\n': target.Append("\\n"); break;
					case '\r': target.Append("\\r"); break;
					case '\t': target.Append("\\t"); break;
					default:
						if (c < 0x20)
							target.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
						else
							target.Append(c);
						break;
				}
			}
		}
	}
}

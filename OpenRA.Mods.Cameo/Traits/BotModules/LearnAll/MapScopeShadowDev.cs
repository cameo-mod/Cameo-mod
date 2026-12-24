#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

// FIFTH-SCOPE-SHADOW-01 (b). The fifth learning scope reads generic, continuous map features. This is its first, shadow-only step: at game end
// the bot seats' raw map vectors are compared field by field and written as ONE row of the read proof. Nothing is learned, no snapshot key is read
// and no decision sees the result: the row exists so that the offline census can tell which fields are the same for every seat of a game.
// The row holds numbers in schema order only. It never holds a map name, title, UID, tileset or any other identity.
// DEV only: a release build has neither this file nor the call.
#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenRA.Mods.CA.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal static class MapScopeShadowDev
	{
		/// <summary>R with no contract: no map effect. The four-scope value is the value.</summary>
		internal const int NeutralR = 1000;

		/// <summary>One field over all seats that carry a vector. Agree: every such seat has the same presence and, when present, the same value.
		/// Value and Present are the first such seat's; with no such seat nothing agrees and nothing is present.</summary>
		internal readonly record struct Field(int Value, bool Present, bool Agree);

		/// <summary>The seat's own map vector, or null when the seat has no provider or the provider has built none.</summary>
		internal static ContextFeatureVector VectorOf(Actor playerActor)
		{
			if (playerActor == null || playerActor.Disposed)
				return null;

			foreach (var provider in playerActor.TraitsImplementing<IBotMapFeatures>())
				return provider.MapFeatures;

			return null;
		}

		/// <summary>One entry per schema field, in schema order. A null entry of <paramref name="seats"/> is a seat without a vector: it is
		/// counted by the caller and takes no part in the comparison. Missing is not zero: a missing field never equals a measured one.</summary>
		internal static Field[] Agree(IReadOnlyList<ContextFeatureVector> seats, out int vectors)
		{
			var names = ContextFeatureVector.SchemaFields(ContextFeatureKind.Map);
			var fields = new Field[names.Count];
			vectors = 0;
			foreach (var seat in seats)
				if (Usable(seat))
					vectors++;

			for (var i = 0; i < names.Count; i++)
			{
				var have = false;
				var agree = true;
				var first = ContextFeatureMeasurement.Missing;
				foreach (var seat in seats)
				{
					if (!Usable(seat))
						continue;

					var m = seat.Fields.TryGetValue(names[i], out var found) && found.Present ? found : ContextFeatureMeasurement.Missing;
					if (!have)
					{
						have = true;
						first = m;
					}
					else if (m.Present != first.Present || (m.Present && m.Value != first.Value))
						agree = false;
				}

				fields[i] = new Field(first.Present ? first.Value : -1, first.Present, have && agree);
			}

			return fields;
		}

		static bool Usable(ContextFeatureVector seat) => seat != null && seat.Kind == ContextFeatureKind.Map;

		/// <summary>The keys of the map row after the common head, without the closing brace. The contract is the exposure record's
		/// (version and SHA-256 over the ordered field names), so a position means the same field in both files.</summary>
		internal static void AppendRow(StringBuilder b, IReadOnlyList<ContextFeatureVector> seats, int contractVersion, string contractSha256)
		{
			var fields = Agree(seats, out var vectors);
			var agreed = 0;
			foreach (var f in fields)
				if (f.Agree)
					agreed++;

			b.Append(",\"seats\":").Append(seats.Count.ToString(CultureInfo.InvariantCulture));
			b.Append(",\"vectors\":").Append(vectors.ToString(CultureInfo.InvariantCulture));
			b.Append(",\"contract_version\":").Append(contractVersion.ToString(CultureInfo.InvariantCulture));
			b.Append(",\"contract_sha256\":\"").Append(IsLowerHex(contractSha256) ? contractSha256 : "").Append('"');
			b.Append(",\"phi_contract\":\"EMPTY\"");
			b.Append(",\"r\":").Append(NeutralR.ToString(CultureInfo.InvariantCulture));
			b.Append(",\"fields\":").Append(fields.Length.ToString(CultureInfo.InvariantCulture));
			b.Append(",\"fields_agreed\":").Append(agreed.ToString(CultureInfo.InvariantCulture));

			b.Append(",\"values\":[");
			for (var i = 0; i < fields.Length; i++)
				b.Append(i > 0 ? "," : "").Append(fields[i].Value.ToString(CultureInfo.InvariantCulture));

			b.Append("],\"present\":[");
			for (var i = 0; i < fields.Length; i++)
				b.Append(i > 0 ? "," : "").Append(fields[i].Present ? '1' : '0');

			b.Append("],\"agree\":[");
			for (var i = 0; i < fields.Length; i++)
				b.Append(i > 0 ? "," : "").Append(fields[i].Agree ? '1' : '0');

			b.Append(']');
		}

		static bool IsLowerHex(string value)
		{
			if (string.IsNullOrEmpty(value) || value.Length > 64)
				return false;

			foreach (var c in value)
				if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))
					return false;

			return true;
		}
	}
}
#endif

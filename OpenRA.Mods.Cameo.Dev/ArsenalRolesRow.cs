#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Text;
using System.Text.Json;

namespace OpenRA.Mods.Cameo.Traits
{
	internal static class ArsenalRolesRow
	{
		internal static void Append(StringBuilder builder, BotArsenalLedger ledger,
			Func<string, (string Role, int Cost, bool Armed)> lookup)
		{
			AiMatchLogWriter.AppendObjectPropertyStart(builder, "arsenal_roles");
			if (ledger != null)
			{
				var i = 0;
				foreach (var (type, _) in ledger.Ordered())
				{
					if (i++ > 0)
						builder.Append(',');
					builder.Append(JsonSerializer.Serialize(type)).Append(":{");
					var facts = lookup != null ? lookup(type) : (Role: "", Cost: 0, Armed: false);
					AiMatchLogWriter.AppendString(builder, "role", facts.Role, true);
					AiMatchLogWriter.AppendNumber(builder, "cost", facts.Cost);
					AiMatchLogWriter.AppendBoolean(builder, "armed", facts.Armed);
					builder.Append('}');
				}
			}

			builder.Append('}');
		}
	}
}

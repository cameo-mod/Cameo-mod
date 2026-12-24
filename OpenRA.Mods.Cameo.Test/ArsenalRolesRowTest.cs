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
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ArsenalRolesRowTest
	{
		static string RepositoryRoot()
		{
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory != null && !File.Exists(Path.Combine(directory.FullName, "mod.config")))
				directory = directory.Parent;
			Assert.That(directory, Is.Not.Null, "repository root not found above test output");
			return directory.FullName;
		}

		[Test]
		public void RolesRowIsOrderedAndDefaultsUnknownFacts()
		{
			var ledger = new BotArsenalLedger();
			ledger.RecordCreated("front");
			ledger.RecordKill("front", "enemy", 800);
			ledger.RecordCreated("unknown");
			var builder = new StringBuilder("{\"before\":true");
			ArsenalRolesRow.Append(builder, ledger,
				type => type == "front" ? ("frontline", 800, true) : ("", 0, false));
			builder.Append('}');
			Assert.That(builder.ToString(), Is.EqualTo("{\"before\":true,\"arsenal_roles\":{\"front\":{\"role\":\"frontline\",\"cost\":800,\"armed\":true},\"unknown\":{\"role\":\"\",\"cost\":0,\"armed\":false}}}"));
		}

		[Test]
		public void NullLedgerWritesAnEmptyRolesObject()
		{
			var builder = new StringBuilder("{\"before\":true");
			ArsenalRolesRow.Append(builder, null, _ => ("", 0, false));
			builder.Append('}');
			Assert.That(builder.ToString(), Is.EqualTo("{\"before\":true,\"arsenal_roles\":{}}"));
		}

		[Test]
		public void WriterAppendsTheRolesPropertyOncePerSeat()
		{
			var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "OpenRA.Mods.Cameo.Dev", "AiMatchLogWriterDev.cs"));
			Assert.That(source.Split(new[] { "AppendArsenalRoles(lines," }, StringSplitOptions.None).Length - 1, Is.EqualTo(1));
		}
	}
}

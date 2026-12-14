using Microsoft.PowerShell.Commands;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Management.Automation;
using System.Text;

namespace SupportWindows
{
	[Cmdlet(VerbsCommon.Get, "VisualStudio")]
	internal class GetVisualStudio : PSCmdlet
	{
		protected override void BeginProcessing()
		{
			base.BeginProcessing();
			RegistryKey VisualStudioSetupRegistryKey =
				Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\Setup");
			string SharedInstallationPathValue = VisualStudioSetupRegistryKey.GetValue("SharedInstallationPath") as string;
			string VisualStudioPath = Path.GetDirectoryName(SharedInstallationPathValue);
			string VisualStudioInstallerPath = Path.Combine(VisualStudioPath, "Installer");
			string VisualStudioWherePath = Path.Combine(VisualStudioInstallerPath, "vswhere.exe");

			//DirectoryInfo VisualStudioSharedInstallation = new DirectoryInfo(SharedInstallationPathValue);
			//VisualStudioSharedInstallation.Parent.GetDirectories("Installer", SearchOption.TopDirectoryOnly);
			VisualStudioSetupRegistryKey.Close();
		}
	}
}

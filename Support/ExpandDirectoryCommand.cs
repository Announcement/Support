using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace Support
{
	[Cmdlet(VerbsData.Expand, "Directory")]
	[OutputType(typeof(FileSystemInfo[]))]
	public class ExpandDirectoryCommand : PSCmdlet
	{
		[Parameter(
			Mandatory = true,
			Position = 0,
			ValueFromPipeline = true,
			ValueFromPipelineByPropertyName = true)]
		public String[] Path { get; set; }
		protected override void BeginProcessing()
		{
		}

		protected override void ProcessRecord()
		{
			foreach (var Location in Path)
			{
				DirectoryInfo directory = new DirectoryInfo(Location);
				ConsumeDirectory(directory);
			}
		}

		protected override void EndProcessing()
		{
		}
		private void ConsumeDirectory(DirectoryInfo directory)
		{
			WriteObject(directory.GetFiles(), true);
			foreach (var child in directory.GetDirectories())
			{
				ConsumeDirectory(child);
			}
			WriteObject(directory);
		}
	}

	[Cmdlet(VerbsCommon.Get, "Permutations")]
	[OutputType(typeof(ArrayList))]
	public class GetPermutationsCommand : PSCmdlet
	{
		[Parameter(
			Mandatory = true,
			Position = 0,
			ValueFromPipeline = true,
			ValueFromPipelineByPropertyName = true)]
		public String[] InputArray { get; set; }
		protected override void BeginProcessing()
		{
		}
		protected override void ProcessRecord()
		{
			var permutations = GetPermutations(InputArray, InputArray.Length);
			foreach (var permutation in permutations)
			{
				WriteObject(permutation);
			}
		}
		protected override void EndProcessing()
		{
		}
		private static IEnumerable<IEnumerable<T>> GetPermutations<T>(IEnumerable<T> list, int length)
		{
			if (length == 1) return list.Select(t => new T[] { t });
			return GetPermutations(list, length - 1)
				.SelectMany(t => list.Where(e => !t.Contains(e)),
					(t1, t2) => t1.Concat(new T[] { t2 }));
		}
	}

	//[Cmdlet(VerbsCommon.Get, "VisualStudio")]
	//[OutputType(typeof(string))]
	//public class GetVisualStudioCommand : PSCmdlet
	//{
	//	protected override void BeginProcessing()
	//	{
	//	}
	//	protected override void ProcessRecord()
	//	{
	//		//Microsoft.Win32.Registry.Key key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\Setup");
	//		//key.GetValue
	//		//char[] sharedInstallationPath = key.GetValue('SharedInstallationPath');
	//		//key.Close();
	//	}
	//	protected override void EndProcessing()
	//	{
	//	}
	//}
	//public class FavoriteStuff
	//{
	//	public int FavoriteNumber { get; set; }
	//	public string FavoritePet { get; set; }
	//}
}

using System.IO;
using System.Management.Automation;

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
		public string[] Path { get; set; }

		protected override void ProcessRecord()
		{
			foreach (string location in Path)
			{
				ConsumeDirectory(new DirectoryInfo(location));
			}
		}

		private void ConsumeDirectory(DirectoryInfo directory)
		{
			WriteObject(directory.GetFiles(), true);
			foreach (DirectoryInfo child in directory.GetDirectories())
			{
				ConsumeDirectory(child);
			}

			WriteObject(directory);
		}
	}
}

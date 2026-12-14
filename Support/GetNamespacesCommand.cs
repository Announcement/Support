using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Management.Automation;
using System.Text;

namespace Support
{

	[Cmdlet(VerbsCommon.Get, "Namespaces")]
	[OutputType(typeof(IEnumerable<string>))]
	public class GetNamespacesCommand : PSCmdlet
	{
		[Parameter(
			Mandatory = false,
			Position = 0,
			ValueFromPipeline = true,
			ValueFromPipelineByPropertyName = true)]
		public String Namespace { get; set; } = "ROOT";
		protected override void BeginProcessing()
		{
			//System.Management.ManagementObjectSearcher CSNameSearcher = new System.Management.ManagementObjectSearcher($"SELECT CSName FROM Win32_OperatingSystem");
			//System.Management.ManagementObjectSearcher CSNameSearcher = new System.Management.ManagementObjectSearcher("ROOT", "SELECT * FROM __NAMESPACE");
			//System.Management.ManagementObjectCollection CSNameResults = CSNameSearcher.Get();

			//System.Management.ManagementObjectSearcher searcher = new System.Management.ManagementObjectSearcher($"SELECT * FROM __NAMESPACE WHERE Name = '{Namespace}'");
		}
		protected override void ProcessRecord()
		{
			//System.Management.ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher()

			List<string> Namespaces = new List<string>();
			//ObjectQuery query = new ObjectQuery("SELECT * FROM __NAMESPACE");
			SelectQuery query = new System.Management.SelectQuery("__NAMESPACE");
			int pointer = 0;

			Namespaces.Add("ROOT");

			while (pointer < Namespaces.Count)
			{
				string currentNamespace = Namespaces[pointer];

				WriteObject(currentNamespace);

				ManagementPath managementPath = new ManagementPath(currentNamespace);
				ManagementScope scope = new ManagementScope(managementPath);

				ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher(scope, query);
				try
				{
					ManagementObjectCollection managementObjects = managementObjectSearcher.Get();


					foreach (ManagementObject managementObject in managementObjects)
					{
						string managementObjectNameProperty = managementObject.GetPropertyValue("Name") as string;

						Namespaces.Add(currentNamespace + "/" + managementObjectNameProperty);
					}

					managementObjects.Dispose();
				}
				catch (ManagementException managementException)
				{
					WriteWarning(managementException.ToString());
				} finally
				{
					managementObjectSearcher.Dispose();

					pointer++;
				}
			}
		}
		protected override void EndProcessing()
		{
		}
		//private string[] GetNamespaces(string namespaceName)
		//{
		//	HashSet<string> namespaces = new HashSet<string>();

		//	namespaces.Add(namespaceName);
		//	WriteObject(namespaceName);

		//	System.Management.ManagementObjectSearcher CSNameSearcher = new System.Management.ManagementObjectSearcher(namespaceName, );
		//	System.Management.ManagementObjectCollection CSNameResults = CSNameSearcher.Get();

		//	foreach (System.Management.ManagementObject CSNameResult in CSNameResults)
		//	{
		//		string name = CSNameResult.GetPropertyValue("Name") as string;
		//		foreach (string NS in GetNamespaces($"{namespaceName}/{name}"))
		//		{
		//			namespaces.Add(NS);
		//		}
		//	}

		//	return namespaces.ToArray<string>();
		//}
	}
}

//function GetNamespaces
//{
//   2 │     param([string]$namespace = 'root')
//   3 │     $namespace
//   4 │
//   5 │     Get-CimInstance -Namespace $namespace -ClassName __NAMESPACE |
//   6 │         ForEach-Object {
//	GetNamespaces "$($_.CimSystemProperties.Namespace)/$($_.CimInstanceProperties.Value)"
//   7 │     }
//   8 │ }
//   9 │
//  10 │ function SearchClasses
//{
//  11 │     [CmdletBinding(PositionalBinding)]
//  12 │     param(
//  13 │         [Parameter(Mandatory, ValueFromPipeline, ValueFromPipelineByPropertyName, ValueFromRemainingArguments)]
//  14 │         [string]$Query,
//  15 │         [switch]$Name,
//  16 │         [switch]$Methods,
//  17 │         [switch]$Properties
//  18 │     )
//  19 │
//  20 │     $CLASSES2 |
//  21 │         Where-Object
//	{
//		(($_.CimClassName - like $Query) -and($Name)) -or(($_.CimClassMethods - like $Query) - and($Methods)) -or(($_.CimClassProperties - like $Query) - and($Properties)) -or(($_.CimCla
//     │ ssMethods - like $Query) - and($Methods)) } |
//  22 │             Select-Object -Property @{ Name = 'Namespace'; Expression = { $_.CimSystemProperties.Namespace } }, @{ Name = 'Name'; Expression = { $_.CimClassName } }, CimClassMethods, CimClassProperties |
//  23 │                 Format-Table @{ Width = 20; Expression = { $_.Namespace }; Label = 'Namespace' }, Name, CimClassMethods, CimClassProperties -GroupBy Namespace
//  24 │ }
//  25 │

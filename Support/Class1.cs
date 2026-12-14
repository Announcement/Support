using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.Management.Automation;

namespace Support
{
	[Cmdlet(VerbsCommon.Get, "LevenshteinDistance")]
	public class GetLevenshteinDistance : PSCmdlet
	{
		public string String1 { get; set; }
		public string String2 { get; set; }
		private char[,] Comparison { get; set; }
		protected override void BeginProcessing()
		{
			//int[]
		}
	}
	//internal class Class1 : PSCmdlet
	//{
	//	protected override void BeginProcessing()
	//	{
	//		CimSession cimSession = CimSession.Create("localhost");
	//	}
	//	//public static void main ()
	//	//{
	//	//	Console.WriteLine("Hello World!");
	//	//}
	//}
}

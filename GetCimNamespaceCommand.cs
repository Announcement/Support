using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Generic;
using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace Support
{
	[Cmdlet(VerbsCommon.Get, "CimNamespace")]
	[OutputType(typeof(CimInstance))]
	[OutputType(typeof(string))]
	public sealed class GetCimNamespaceCommand : PSCmdlet
	{
		private readonly object _cancellationLock = new object();
		private CancellationTokenSource _cancellation;
		private CimSession _session;

		[Parameter(Position = 0)]
		public string Namespace { get; set; } = "root";

		[Parameter]
		public SwitchParameter AsString { get; set; }

		[Parameter]
		[ValidateRange(1, 4)]
		public int ThrottleLimit { get; set; } = 2;

		protected override void BeginProcessing()
		{
			base.BeginProcessing();
			_cancellation = new CancellationTokenSource();

			try
			{
				_session = CimSession.Create("localhost");
			}
			catch (Exception exception)
			{
				WriteNamespaceError(exception, Namespace, "CimSessionCreationFailed");
			}
		}

		protected override void EndProcessing()
		{
			try
			{
				if (_session == null)
				{
					return;
				}

				string rootNamespace;
				try
				{
					rootNamespace = NormalizeNamespace(Namespace);
				}
				catch (ArgumentException exception)
				{
					WriteNamespaceError(exception, Namespace, "InvalidCimNamespace");
					return;
				}

				EnumerateTree(rootNamespace);
			}
			finally
			{
				if (_session != null)
				{
					_session.Dispose();
					_session = null;
				}

				lock (_cancellationLock)
				{
					if (_cancellation != null)
					{
						_cancellation.Dispose();
						_cancellation = null;
					}
				}

				base.EndProcessing();
			}
		}

		protected override void StopProcessing()
		{
			lock (_cancellationLock)
			{
				if (_cancellation != null)
				{
					_cancellation.Cancel();
				}
			}
		}

		private void EnumerateTree(string rootNamespace)
		{
			var pendingNamespaces = new Queue<string>();
			var visitedNamespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var activeNamespaces = new Dictionary<Task<EnumerationResult>, string>();
			pendingNamespaces.Enqueue(rootNamespace);
			visitedNamespaces.Add(rootNamespace);

			while ((pendingNamespaces.Count > 0 || activeNamespaces.Count > 0)
				&& !_cancellation.IsCancellationRequested)
			{
				while (pendingNamespaces.Count > 0
					&& activeNamespaces.Count < ThrottleLimit
					&& !_cancellation.IsCancellationRequested)
				{
					string namespaceName = pendingNamespaces.Dequeue();
					activeNamespaces.Add(EnumerateNamespaceAsync(namespaceName), namespaceName);
				}

				if (activeNamespaces.Count == 0)
				{
					break;
				}

				Task<EnumerationResult> completedTask = Task.WhenAny(activeNamespaces.Keys).GetAwaiter().GetResult();
				string currentNamespace = activeNamespaces[completedTask];
				activeNamespaces.Remove(completedTask);

				EnumerationResult result;
				try
				{
					result = completedTask.GetAwaiter().GetResult();
				}
				catch (OperationCanceledException)
				{
					continue;
				}
				catch (Exception exception)
				{
					WriteNamespaceError(exception, currentNamespace, "CimNamespaceEnumerationFailed");
					continue;
				}

				if (_cancellation.IsCancellationRequested)
				{
					break;
				}

				ProcessNamespaceResults(currentNamespace, result, pendingNamespaces, visitedNamespaces);
			}

			if (activeNamespaces.Count > 0)
			{
				try
				{
					Task.WhenAll(activeNamespaces.Keys).GetAwaiter().GetResult();
				}
				catch (OperationCanceledException)
				{
				}
				catch (Exception)
				{
					if (!_cancellation.IsCancellationRequested)
					{
						throw;
					}
				}
			}
		}

		private void ProcessNamespaceResults(
			string namespaceName,
			EnumerationResult result,
			Queue<string> pendingNamespaces,
			HashSet<string> visitedNamespaces)
		{
			if (result.Error != null)
			{
				WriteNamespaceError(result.Error, namespaceName, "CimNamespaceEnumerationFailed");
			}

			foreach (CimInstance namespaceInstance in result.Items)
			{
				string childName;
				try
				{
					childName = GetChildNamespaceName(namespaceInstance);
				}
				catch (Exception exception)
				{
					WriteNamespaceError(exception, namespaceName, "InvalidCimNamespaceResult");
					continue;
				}

				if (childName == null)
				{
					WriteNamespaceError(
						new InvalidOperationException("The __NAMESPACE instance did not contain a valid Name property."),
						namespaceName,
						"InvalidCimNamespaceResult");
					continue;
				}

				string fullName = namespaceName + "/" + childName;
				if (visitedNamespaces.Add(fullName))
				{
					pendingNamespaces.Enqueue(fullName);
				}

				WriteNamespace(namespaceInstance, fullName);
			}
		}

		private void WriteNamespace(CimInstance namespaceInstance, string fullName)
		{
			if (AsString)
			{
				WriteObject(fullName);
				return;
			}

			PSObject output = PSObject.AsPSObject(namespaceInstance);
			SetPipelineProperty(output, "Namespace", fullName);
			SetPipelineProperty(output, "ClassName", "*");
			WriteObject(output);
		}

		private static void SetPipelineProperty(PSObject output, string name, object value)
		{
			PSNoteProperty existing = output.Properties[name] as PSNoteProperty;
			if (existing != null)
			{
				existing.Value = value;
			}
			else if (output.Properties[name] == null)
			{
				output.Properties.Add(new PSNoteProperty(name, value));
			}
			else
			{
				throw new InvalidOperationException(
					"The CIM namespace instance already contains a non-note property named '" + name + "'.");
			}
		}

		private async Task<EnumerationResult> EnumerateNamespaceAsync(string namespaceName)
		{
			try
			{
				return await CollectAsync(
					_session.EnumerateInstancesAsync(namespaceName, "__NAMESPACE"),
					_cancellation.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return new EnumerationResult(new List<CimInstance>(), null);
			}
			catch (Exception exception)
			{
				return new EnumerationResult(new List<CimInstance>(), exception);
			}
		}

		private static async Task<EnumerationResult> CollectAsync(
			IObservable<CimInstance> results,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var completion = new TaskCompletionSource<EnumerationResult>(
				TaskCreationOptions.RunContinuationsAsynchronously);
			var collectedResults = new List<CimInstance>();
			var observer = new ResultObserver(collectedResults, completion);
			IDisposable subscription = results.Subscribe(observer);

			try
			{
				using (cancellationToken.Register(() =>
				{
					completion.TrySetCanceled();
					subscription.Dispose();
				}))
				{
					return await completion.Task.ConfigureAwait(false);
				}
			}
			finally
			{
				subscription.Dispose();
			}
		}

		private void WriteNamespaceError(Exception exception, string namespaceName, string errorId)
		{
			ErrorCategory category = IsAccessDenied(exception)
				? ErrorCategory.PermissionDenied
				: ErrorCategory.ReadError;
			WriteError(new ErrorRecord(exception, errorId, category, namespaceName));
		}

		private static bool IsAccessDenied(Exception exception)
		{
			if (exception is UnauthorizedAccessException || exception is SecurityException)
			{
				return true;
			}

			var cimException = exception as CimException;
			return cimException != null
				&& (String.Equals(cimException.NativeErrorCode.ToString(), "AccessDenied", StringComparison.OrdinalIgnoreCase)
					|| String.Equals(cimException.StatusCode.ToString(), "AccessDenied", StringComparison.OrdinalIgnoreCase));
		}

		private static string NormalizeNamespace(string namespaceName)
		{
			if (String.IsNullOrWhiteSpace(namespaceName))
			{
				throw new ArgumentException("A CIM namespace must be specified.", nameof(namespaceName));
			}

			string normalized = namespaceName.Trim().Replace('\\', '/').Trim('/');
			if (normalized.Length == 0)
			{
				throw new ArgumentException("A CIM namespace must be specified.", nameof(namespaceName));
			}

			return normalized;
		}

		private static string GetChildNamespaceName(CimInstance namespaceInstance)
		{
			CimProperty nameProperty = namespaceInstance.CimInstanceProperties["Name"];
			string name = nameProperty == null ? null : nameProperty.Value as string;
			if (String.IsNullOrWhiteSpace(name) || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
			{
				return null;
			}

			return name.Trim();
		}

		private sealed class ResultObserver : IObserver<CimInstance>
		{
			private readonly object _resultsLock = new object();
			private readonly IList<CimInstance> _results;
			private readonly TaskCompletionSource<EnumerationResult> _completion;

			public ResultObserver(
				IList<CimInstance> results,
				TaskCompletionSource<EnumerationResult> completion)
			{
				_results = results;
				_completion = completion;
			}

			public void OnNext(CimInstance value)
			{
				lock (_resultsLock)
				{
					_results.Add(value);
				}
			}

			public void OnError(Exception error)
			{
				lock (_resultsLock)
				{
					_completion.TrySetResult(new EnumerationResult(new List<CimInstance>(_results), error));
				}
			}

			public void OnCompleted()
			{
				lock (_resultsLock)
				{
					_completion.TrySetResult(new EnumerationResult(new List<CimInstance>(_results), null));
				}
			}
		}

		private sealed class EnumerationResult
		{
			public EnumerationResult(IList<CimInstance> items, Exception error)
			{
				Items = items;
				Error = error;
			}

			public IList<CimInstance> Items { get; private set; }
			public Exception Error { get; private set; }
		}
	}
}

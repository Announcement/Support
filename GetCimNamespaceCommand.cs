using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Generic;
using Microsoft.Management.Infrastructure.Options;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Management.Automation;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace Support
{
	[Cmdlet(VerbsCommon.Get, "CimNamespace")]
	[OutputType(typeof(CimInstance))]
	[OutputType(typeof(ManagementObject))]
	[OutputType(typeof(string))]
	public sealed class GetCimNamespaceCommand : PSCmdlet
	{
		private readonly object _cancellationLock = new object();
		private CancellationTokenSource _cancellation;
		private Stopwatch _commandTimer;
		private CimSession _session;
		private bool _backendReady;
		private int _scannedNamespaces;
		private int _emittedNamespaces;
		private int _accessDeniedNamespaces;
		private int _failedNamespaces;

		[Parameter(Position = 0)]
		public string Namespace { get; set; } = "root";

		[Parameter]
		[ValidateSet("CimSession", "DCom", "SystemManagement")]
		public string Backend { get; set; } = "CimSession";

		[Parameter]
		public SwitchParameter AsString { get; set; }

		[Parameter]
		[ValidateRange(1, 16)]
		public int ThrottleLimit { get; set; } = 2;

		protected override void BeginProcessing()
		{
			base.BeginProcessing();
			_cancellation = new CancellationTokenSource();
			_commandTimer = Stopwatch.StartNew();

			if (String.Equals(Backend, "SystemManagement", StringComparison.OrdinalIgnoreCase)
				&& !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
			{
				WriteError(new ErrorRecord(
					new PlatformNotSupportedException("The SystemManagement backend is available only on Windows."),
					"SystemManagementBackendWindowsOnly",
					ErrorCategory.NotImplemented,
					Backend));
				return;
			}

			if (String.Equals(Backend, "DCom", StringComparison.OrdinalIgnoreCase)
				&& !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
			{
				WriteError(new ErrorRecord(
					new PlatformNotSupportedException("The DCom backend is available only on Windows."),
					"DComBackendWindowsOnly",
					ErrorCategory.NotImplemented,
					Backend));
				return;
			}

			try
			{
				if (String.Equals(Backend, "DCom", StringComparison.OrdinalIgnoreCase))
				{
					using (var options = new DComSessionOptions())
					{
						_session = CimSession.Create("localhost", options);
					}
				}
				else if (!String.Equals(Backend, "SystemManagement", StringComparison.OrdinalIgnoreCase))
				{
					_session = CimSession.Create("localhost");
				}

				_backendReady = true;
			}
			catch (Exception exception)
			{
				string errorId = String.Equals(Backend, "DCom", StringComparison.OrdinalIgnoreCase)
					? "DComSessionCreationFailed"
					: "CimSessionCreationFailed";
				if (String.Equals(Backend, "DCom", StringComparison.OrdinalIgnoreCase))
				{
					ErrorCategory category = IsAccessDenied(exception)
						? ErrorCategory.PermissionDenied
						: ErrorCategory.ReadError;
					WriteError(new ErrorRecord(exception, errorId, category, "localhost"));
				}
				else
				{
					WriteNamespaceError(exception, Namespace, errorId);
				}
			}
		}

		protected override void EndProcessing()
		{
			try
			{
				if (!_backendReady)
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

				try
				{
					EnumerateTree(rootNamespace);
				}
				finally
				{
					_commandTimer.Stop();
					WriteVerbose(String.Format(
						CultureInfo.InvariantCulture,
						"Backend={0}; namespaces_scanned={1}; namespaces_emitted={2}; access_denied={3}; failures={4}; total_ms={5}.",
						Backend,
						_scannedNamespaces,
						_emittedNamespaces,
						_accessDeniedNamespaces,
						_failedNamespaces,
						_commandTimer.ElapsedMilliseconds));
				}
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

			try
			{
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

					WriteEnumerationProgress(_scannedNamespaces, activeNamespaces.Count, pendingNamespaces.Count);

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
						_scannedNamespaces++;
						_failedNamespaces++;
						continue;
					}

					if (_cancellation.IsCancellationRequested)
					{
						DisposeManagementObjects(result.Items);
						break;
					}

					bool accessDenied;
					int emitted = ProcessNamespaceResults(
						currentNamespace,
						result,
						pendingNamespaces,
						visitedNamespaces,
						out accessDenied);
					_scannedNamespaces++;
					_emittedNamespaces += emitted;
					if (accessDenied)
					{
						_accessDeniedNamespaces++;
					}
					else if (result.Error != null)
					{
						_failedNamespaces++;
					}

					WriteNamespaceInstrumentation(currentNamespace, result, emitted, accessDenied);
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
			finally
			{
				var progress = new ProgressRecord(
					1,
					"Enumerating CIM namespaces",
					_cancellation.IsCancellationRequested
						? String.Format("Cancelled after scanning {0} namespace(s).", _scannedNamespaces)
						: String.Format("Completed after scanning {0} namespace(s).", _scannedNamespaces))
				{
					RecordType = ProgressRecordType.Completed
				};
				WriteProgress(progress);
			}
		}

		private void WriteEnumerationProgress(int scannedNamespaces, int activeNamespaces, int pendingNamespaces)
		{
			var progress = new ProgressRecord(
				1,
				"Enumerating CIM namespaces",
				String.Format(
					"Scanned {0} namespace(s); {1} active and {2} queued.",
					scannedNamespaces,
					activeNamespaces,
					pendingNamespaces))
			{
				PercentComplete = -1
			};
			WriteProgress(progress);
		}

		private int ProcessNamespaceResults(
			string namespaceName,
			EnumerationResult result,
			Queue<string> pendingNamespaces,
			HashSet<string> visitedNamespaces,
			out bool accessDenied)
		{
			accessDenied = false;
			if (result.Error != null)
			{
				accessDenied = IsAccessDenied(result.Error);
				WriteNamespaceError(result.Error, namespaceName, "CimNamespaceEnumerationFailed");
				if (accessDenied)
				{
					DisposeManagementObjects(result.Items);
					return 0;
				}
			}

			int emitted = 0;
			foreach (NamespaceItem namespaceItem in result.Items)
			{
				string childName;
				try
				{
					childName = GetChildNamespaceName(namespaceItem.Instance);
				}
				catch (Exception exception)
				{
					WriteNamespaceError(exception, namespaceName, "InvalidCimNamespaceResult");
					DisposeManagementObject(namespaceItem.Instance);
					continue;
				}

				if (childName == null)
				{
					WriteNamespaceError(
						new InvalidOperationException("The __NAMESPACE instance did not contain a valid Name property."),
						namespaceName,
						"InvalidCimNamespaceResult");
					DisposeManagementObject(namespaceItem.Instance);
					continue;
				}

				string fullName = namespaceName + "/" + childName;
				if (visitedNamespaces.Add(fullName))
				{
					pendingNamespaces.Enqueue(fullName);
				}

				WriteNamespace(namespaceItem.Instance, fullName);
				emitted++;
			}

			return emitted;
		}

		private void WriteNamespace(object namespaceInstance, string fullName)
		{
			if (AsString)
			{
				WriteObject(fullName);
				DisposeManagementObject(namespaceInstance);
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
			Stopwatch timer = Stopwatch.StartNew();
			try
			{
				if (String.Equals(Backend, "SystemManagement", StringComparison.OrdinalIgnoreCase))
				{
					return await EnumerateSystemManagementAsync(namespaceName, timer).ConfigureAwait(false);
				}

				// Reuse the required enumeration as the authoritative access check instead of issuing a duplicate probe.
				CimEnumerationResult cimResult = await CollectAsync(
					_session.EnumerateInstancesAsync(namespaceName, "__NAMESPACE"),
					_cancellation.Token).ConfigureAwait(false);
				var items = new List<NamespaceItem>(cimResult.Items.Count);
				foreach (CimInstance instance in cimResult.Items)
				{
					items.Add(new NamespaceItem(instance));
				}

				timer.Stop();
				return new EnumerationResult(items, cimResult.Error, timer.ElapsedMilliseconds);
			}
			catch (OperationCanceledException)
			{
				timer.Stop();
				return new EnumerationResult(new List<NamespaceItem>(), null, timer.ElapsedMilliseconds);
			}
			catch (Exception exception)
			{
				timer.Stop();
				return new EnumerationResult(new List<NamespaceItem>(), exception, timer.ElapsedMilliseconds);
			}
		}

		private async Task<EnumerationResult> EnumerateSystemManagementAsync(
			string namespaceName,
			Stopwatch timer)
		{
			CancellationToken cancellationToken = _cancellation.Token;
			cancellationToken.ThrowIfCancellationRequested();

			var items = new List<NamespaceItem>();
			var itemsLock = new object();
			Exception callbackError = null;
			var completion = new TaskCompletionSource<ManagementStatus>(
				TaskCreationOptions.RunContinuationsAsynchronously);
			string scopePath = "\\\\.\\"
				+ namespaceName.Replace('/', '\\');
			var scope = new ManagementScope(scopePath);

			using (var searcher = new ManagementObjectSearcher(
				scope,
				new ObjectQuery("SELECT * FROM __NAMESPACE")))
			{
				var observer = new ManagementOperationObserver();
				ObjectReadyEventHandler objectReady = (sender, eventArgs) =>
				{
					lock (itemsLock)
					{
						ManagementObject managementObject = eventArgs.NewObject as ManagementObject;
						if (managementObject == null)
						{
							callbackError = new InvalidOperationException(
								"System.Management returned a namespace result that was not a ManagementObject.");
							return;
						}

						items.Add(new NamespaceItem(managementObject));
					}
				};
				CompletedEventHandler completed = (sender, eventArgs) =>
				{
					completion.TrySetResult(eventArgs.Status);
				};

				observer.ObjectReady += objectReady;
				observer.Completed += completed;
				try
				{
					using (cancellationToken.Register(observer.Cancel))
					{
						searcher.Get(observer);
						ManagementStatus status = await completion.Task.ConfigureAwait(false);
						timer.Stop();

						List<NamespaceItem> collectedItems;
						Exception error;
						lock (itemsLock)
						{
							collectedItems = new List<NamespaceItem>(items);
							error = callbackError;
						}

						if (cancellationToken.IsCancellationRequested)
						{
							DisposeManagementObjects(collectedItems);
							throw new OperationCanceledException(cancellationToken);
						}

						if (status != ManagementStatus.NoError)
						{
							error = new ManagementStatusException(status);
						}

						return new EnumerationResult(collectedItems, error, timer.ElapsedMilliseconds);
					}
				}
				finally
				{
					observer.ObjectReady -= objectReady;
					observer.Completed -= completed;
				}
			}
		}

		private static async Task<CimEnumerationResult> CollectAsync(
			IObservable<CimInstance> results,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var completion = new TaskCompletionSource<CimEnumerationResult>(
				TaskCreationOptions.RunContinuationsAsynchronously);
			var collectedResults = new List<CimInstance>();
			var observer = new CimResultObserver(collectedResults, completion);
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
			if (IsAccessDenied(exception))
			{
				WriteVerbose(String.Format(
					"Skipping CIM namespace '{0}' because the current caller does not have enumeration access.",
					namespaceName));
				return;
			}

			WriteError(new ErrorRecord(exception, errorId, ErrorCategory.ReadError, namespaceName));
		}

		private void WriteNamespaceInstrumentation(
			string namespaceName,
			EnumerationResult result,
			int emitted,
			bool accessDenied)
		{
			string status = accessDenied
				? "access-denied"
				: result.Error == null ? "ok" : "error";
			WriteVerbose(String.Format(
				CultureInfo.InvariantCulture,
				"Backend={0}; namespace='{1}'; status={2}; instances_received={3}; namespaces_emitted={4}; elapsed_ms={5}.",
				Backend,
				namespaceName,
				status,
				result.Items.Count,
				emitted,
				result.ElapsedMilliseconds));
		}

		private static void DisposeManagementObjects(IEnumerable<NamespaceItem> items)
		{
			foreach (NamespaceItem item in items)
			{
				DisposeManagementObject(item.Instance);
			}
		}

		private static void DisposeManagementObject(object instance)
		{
			ManagementObject managementObject = instance as ManagementObject;
			if (managementObject != null)
			{
				managementObject.Dispose();
			}
		}

		private static bool IsAccessDenied(Exception exception)
		{
			if (exception is UnauthorizedAccessException || exception is SecurityException)
			{
				return true;
			}

			var managementStatusException = exception as ManagementStatusException;
			if (managementStatusException != null
				&& managementStatusException.Status == ManagementStatus.AccessDenied)
			{
				return true;
			}

			var managementException = exception as ManagementException;
			if (managementException != null
				&& managementException.ErrorCode == ManagementStatus.AccessDenied)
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

		private static string GetChildNamespaceName(object namespaceInstance)
		{
			string name;
			var cimInstance = namespaceInstance as CimInstance;
			if (cimInstance != null)
			{
				CimProperty nameProperty = cimInstance.CimInstanceProperties["Name"];
				name = nameProperty == null ? null : nameProperty.Value as string;
			}
			else
			{
				var managementObject = namespaceInstance as ManagementObject;
				name = managementObject == null ? null : managementObject["Name"] as string;
			}

			if (String.IsNullOrWhiteSpace(name) || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
			{
				return null;
			}

			return name.Trim();
		}

		private sealed class CimResultObserver : IObserver<CimInstance>
		{
			private readonly object _resultsLock = new object();
			private readonly IList<CimInstance> _results;
			private readonly TaskCompletionSource<CimEnumerationResult> _completion;

			public CimResultObserver(
				IList<CimInstance> results,
				TaskCompletionSource<CimEnumerationResult> completion)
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
					_completion.TrySetResult(new CimEnumerationResult(new List<CimInstance>(_results), error));
				}
			}

			public void OnCompleted()
			{
				lock (_resultsLock)
				{
					_completion.TrySetResult(new CimEnumerationResult(new List<CimInstance>(_results), null));
				}
			}
		}

		private sealed class NamespaceItem
		{
			public NamespaceItem(object instance)
			{
				Instance = instance;
			}

			public object Instance { get; private set; }
		}

		private sealed class EnumerationResult
		{
			public EnumerationResult(IList<NamespaceItem> items, Exception error, long elapsedMilliseconds)
			{
				Items = items;
				Error = error;
				ElapsedMilliseconds = elapsedMilliseconds;
			}

			public IList<NamespaceItem> Items { get; private set; }
			public Exception Error { get; private set; }
			public long ElapsedMilliseconds { get; private set; }
		}

		private sealed class CimEnumerationResult
		{
			public CimEnumerationResult(IList<CimInstance> items, Exception error)
			{
				Items = items;
				Error = error;
			}

			public IList<CimInstance> Items { get; private set; }
			public Exception Error { get; private set; }
		}

		private sealed class ManagementStatusException : Exception
		{
			public ManagementStatusException(ManagementStatus status)
				: base("System.Management namespace query failed with status " + status + ".")
			{
				Status = status;
			}

			public ManagementStatus Status { get; private set; }
		}
	}
}

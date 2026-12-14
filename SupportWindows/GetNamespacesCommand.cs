using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Generic;
using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace SupportWindows
{
	[Cmdlet(VerbsCommon.Get, "Namespaces")]
	[OutputType(typeof(string))]
	[OutputType(typeof(CimClass))]
	public sealed class GetNamespacesCommand : PSCmdlet
	{
		private readonly object _cancellationLock = new object();
		private CancellationTokenSource _cancellation;
		private CimSession _session;

		[Parameter(Position = 0)]
		public string Namespace { get; set; } = "root";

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
			pendingNamespaces.Enqueue(rootNamespace);
			visitedNamespaces.Add(rootNamespace);

			while (pendingNamespaces.Count > 0 && !_cancellation.IsCancellationRequested)
			{
				string currentNamespace = pendingNamespaces.Dequeue();
				Task<EnumerationResult<CimInstance>> childNamespacesTask = EnumerateChildNamespacesAsync(currentNamespace);
				Task<EnumerationResult<CimClass>> classesTask = EnumerateClassesAsync(currentNamespace);

				EnumerationResult<CimInstance> childNamespaces = GetResultsOrReport(childNamespacesTask, currentNamespace, "CimNamespaceEnumerationFailed");
				EnumerationResult<CimClass> classes = GetResultsOrReport(classesTask, currentNamespace, "CimClassEnumerationFailed");

				if (childNamespaces != null)
				{
					if (childNamespaces.Error == null)
					{
						WriteObject(currentNamespace);
					}

					foreach (CimInstance childNamespace in childNamespaces.Items)
					{
						string childName;
						try
						{
							childName = GetChildNamespaceName(childNamespace);
						}
						catch (Exception exception)
						{
							WriteNamespaceError(exception, currentNamespace, "InvalidCimNamespaceResult");
							continue;
						}

						if (childName == null)
						{
							WriteNamespaceError(
								new InvalidOperationException("The __NAMESPACE instance did not contain a valid Name property."),
								currentNamespace,
								"InvalidCimNamespaceResult");
							continue;
						}

						string fullName = currentNamespace + "/" + childName;
						if (visitedNamespaces.Add(fullName))
						{
							pendingNamespaces.Enqueue(fullName);
						}
					}
				}

				if (classes != null)
				{
					foreach (CimClass cimClass in classes.Items)
					{
						WriteObject(cimClass);
					}
				}
			}
		}

		private async Task<EnumerationResult<CimInstance>> EnumerateChildNamespacesAsync(string namespaceName)
		{
			return await CollectAsync(
				_session.EnumerateInstancesAsync(namespaceName, "__NAMESPACE"),
				_cancellation.Token).ConfigureAwait(false);
		}

		private async Task<EnumerationResult<CimClass>> EnumerateClassesAsync(string namespaceName)
		{
			return await CollectAsync(
				_session.EnumerateClassesAsync(namespaceName),
				_cancellation.Token).ConfigureAwait(false);
		}

		private static async Task<EnumerationResult<T>> CollectAsync<T>(
			IObservable<T> results,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var completion = new TaskCompletionSource<EnumerationResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
			var collectedResults = new List<T>();
			var observer = new ResultObserver<T>(
				collectedResults,
				completion);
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

		private EnumerationResult<T> GetResultsOrReport<T>(Task<EnumerationResult<T>> task, string namespaceName, string errorId)
		{
			try
			{
				EnumerationResult<T> result = task.GetAwaiter().GetResult();
				if (_cancellation.IsCancellationRequested)
				{
					return null;
				}

				if (result.Error != null)
				{
					WriteNamespaceError(result.Error, namespaceName, errorId);
				}

				return result;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception exception)
			{
				if (!_cancellation.IsCancellationRequested)
				{
					WriteNamespaceError(exception, namespaceName, errorId);
				}

				return null;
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

		private static string GetChildNamespaceName(CimInstance childNamespace)
		{
			CimProperty nameProperty = childNamespace.CimInstanceProperties["Name"];
			string name = nameProperty == null ? null : nameProperty.Value as string;
			if (String.IsNullOrWhiteSpace(name) || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
			{
				return null;
			}

			return name.Trim();
		}

		private sealed class ResultObserver<T> : IObserver<T>
		{
			private readonly object _resultsLock = new object();
			private readonly IList<T> _results;
			private readonly TaskCompletionSource<EnumerationResult<T>> _completion;

			public ResultObserver(IList<T> results, TaskCompletionSource<EnumerationResult<T>> completion)
			{
				_results = results;
				_completion = completion;
			}

			public void OnNext(T value)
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
					_completion.TrySetResult(new EnumerationResult<T>(new List<T>(_results), error));
				}
			}

			public void OnCompleted()
			{
				lock (_resultsLock)
				{
					_completion.TrySetResult(new EnumerationResult<T>(new List<T>(_results), null));
				}
			}
		}

		private sealed class EnumerationResult<T>
		{
			public EnumerationResult(IList<T> items, Exception error)
			{
				Items = items;
				Error = error;
			}

			public IList<T> Items { get; private set; }
			public Exception Error { get; private set; }
		}
	}
}

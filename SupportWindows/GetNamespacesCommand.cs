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
			var activeNamespaces = new Dictionary<Task<NamespaceResult>, string>();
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

				Task<NamespaceResult> completedTask = Task.WhenAny(activeNamespaces.Keys).GetAwaiter().GetResult();
				string currentNamespace = activeNamespaces[completedTask];
				activeNamespaces.Remove(completedTask);

				NamespaceResult result;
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
			NamespaceResult result,
			Queue<string> pendingNamespaces,
			HashSet<string> visitedNamespaces)
		{
			ReportEnumerationError(result.ChildNamespaces, namespaceName, "CimNamespaceEnumerationFailed");
			ReportEnumerationError(result.Classes, namespaceName, "CimClassEnumerationFailed");

			if (result.ChildNamespaces.Error == null)
			{
				WriteObject(namespaceName);
			}

			foreach (CimInstance childNamespace in result.ChildNamespaces.Items)
			{
				string childName;
				try
				{
					childName = GetChildNamespaceName(childNamespace);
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
			}

			foreach (CimClass cimClass in result.Classes.Items)
			{
				WriteObject(cimClass);
			}
		}

		private void ReportEnumerationError<T>(
			EnumerationResult<T> result,
			string namespaceName,
			string errorId)
		{
			if (result.Error != null)
			{
				WriteNamespaceError(result.Error, namespaceName, errorId);
			}
		}

		private async Task<NamespaceResult> EnumerateNamespaceAsync(string namespaceName)
		{
			Task<EnumerationResult<CimInstance>> childNamespacesTask =
				EnumerateChildNamespacesAsync(namespaceName);
			Task<EnumerationResult<CimClass>> classesTask =
				EnumerateClassesAsync(namespaceName);

			await Task.WhenAll(childNamespacesTask, classesTask).ConfigureAwait(false);
			return new NamespaceResult(
				await childNamespacesTask.ConfigureAwait(false),
				await classesTask.ConfigureAwait(false));
		}

		private async Task<EnumerationResult<CimInstance>> EnumerateChildNamespacesAsync(string namespaceName)
		{
			return await EnumerateAsync(
				() => _session.EnumerateInstancesAsync(namespaceName, "__NAMESPACE")).ConfigureAwait(false);
		}

		private async Task<EnumerationResult<CimClass>> EnumerateClassesAsync(string namespaceName)
		{
			return await EnumerateAsync(
				() => _session.EnumerateClassesAsync(namespaceName)).ConfigureAwait(false);
		}

		private async Task<EnumerationResult<T>> EnumerateAsync<T>(Func<IObservable<T>> startEnumeration)
		{
			try
			{
				return await CollectAsync(startEnumeration(), _cancellation.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return new EnumerationResult<T>(new List<T>(), null);
			}
			catch (Exception exception)
			{
				return new EnumerationResult<T>(new List<T>(), exception);
			}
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

		private sealed class NamespaceResult
		{
			public NamespaceResult(
				EnumerationResult<CimInstance> childNamespaces,
				EnumerationResult<CimClass> classes)
			{
				ChildNamespaces = childNamespaces;
				Classes = classes;
			}

			public EnumerationResult<CimInstance> ChildNamespaces { get; private set; }
			public EnumerationResult<CimClass> Classes { get; private set; }
		}
	}
}

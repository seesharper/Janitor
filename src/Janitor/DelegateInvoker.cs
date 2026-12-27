using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace Janitor;

/// <summary>
/// The values available to a scheduled task or a state handler when it is invoked.
/// </summary>
internal readonly record struct InvocationContext(
    string TaskName,
    IServiceScope Scope,
    CancellationToken CancellationToken,
    TaskState State = default,
    Exception? Exception = null);

/// <summary>
/// Invokes a user supplied delegate, resolving its parameters and adapting its return value to a <see cref="Task"/>.
/// </summary>
/// <remarks>
/// The delegate signature is validated and the way each parameter is resolved is worked out once,
/// when the invoker is created, so that mistakes surface when the task is scheduled rather than
/// when it runs.
/// </remarks>
internal sealed class DelegateInvoker
{
    private readonly Delegate _delegate;
    private readonly Func<InvocationContext, object?>[] _argumentResolvers;
    private readonly Func<object?, Task> _toTask;

    private DelegateInvoker(Delegate @delegate, Func<InvocationContext, object?>[] argumentResolvers, Func<object?, Task> toTask)
    {
        _delegate = @delegate;
        _argumentResolvers = argumentResolvers;
        _toTask = toTask;
    }

    /// <summary>
    /// Creates an invoker for a scheduled task. Besides registered services, the task can take
    /// a <see cref="CancellationToken"/> and the <see cref="IServiceScope"/> created for the execution.
    /// </summary>
    public static DelegateInvoker ForScheduledTask(Delegate taskHandler, string parameterName) =>
        Create(taskHandler, parameterName, static type =>
            type == typeof(CancellationToken) ? static context => context.CancellationToken :
            type == typeof(IServiceScope) ? static context => context.Scope :
            null);

    /// <summary>
    /// Creates an invoker for a state handler. Besides registered services, the handler can take the
    /// task name (<see cref="string"/>), the new <see cref="TaskState"/>, the <see cref="Exception"/>
    /// that caused a failure (or null) and the <see cref="IServiceScope"/> created for the invocation.
    /// </summary>
    public static DelegateInvoker ForStateHandler(Delegate stateHandler, string parameterName) =>
        Create(stateHandler, parameterName, static type =>
            type == typeof(string) ? static context => context.TaskName :
            type == typeof(TaskState) ? static context => context.State :
            type == typeof(Exception) ? static context => context.Exception :
            type == typeof(IServiceScope) ? static context => context.Scope :
            null);

    public Task InvokeAsync(InvocationContext context)
    {
        var arguments = new object?[_argumentResolvers.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = _argumentResolvers[i](context);
        }

        object? result;
        try
        {
            result = _delegate.DynamicInvoke(arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // Surface the exception thrown by the delegate rather than the reflection wrapper.
            ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }

        return _toTask(result);
    }

    private static DelegateInvoker Create(Delegate handler, string parameterName, Func<Type, Func<InvocationContext, object?>?> resolveWellKnownType)
    {
        // The delegate type's Invoke method describes the signature as seen by the caller, which is
        // not always the same as handler.Method (for instance for delegates closed over their first argument).
        var signature = handler.GetType().GetMethod("Invoke")!;

        var argumentResolvers = signature.GetParameters().Select(parameter =>
        {
            var parameterType = parameter.ParameterType;
            if (parameterType.IsByRef)
            {
                throw new ArgumentException($"The parameter '{parameter.Name}' is passed by reference (ref, in or out), which is not supported.", parameterName);
            }

            return resolveWellKnownType(parameterType)
                ?? (context => context.Scope.ServiceProvider.GetRequiredService(parameterType));
        }).ToArray();

        return new DelegateInvoker(handler, argumentResolvers, CreateTaskAdapter(handler, signature.ReturnType, parameterName));
    }

    private static Func<object?, Task> CreateTaskAdapter(Delegate handler, Type returnType, string parameterName)
    {
        if (returnType == typeof(void))
        {
            if (handler.Method.IsDefined(typeof(AsyncStateMachineAttribute), inherit: false))
            {
                throw new ArgumentException("'async void' delegates are not supported because they can't be awaited. Return a Task instead.", parameterName);
            }

            return static _ => Task.CompletedTask;
        }

        if (typeof(Task).IsAssignableFrom(returnType))
        {
            return static result => (Task?)result ?? throw new InvalidOperationException("The delegate returned null instead of a Task.");
        }

        if (returnType == typeof(ValueTask))
        {
            return static result => ((ValueTask)result!).AsTask();
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            var asTask = returnType.GetMethod(nameof(ValueTask<object>.AsTask), Type.EmptyTypes)!;
            return result => (Task)asTask.Invoke(result, null)!;
        }

        throw new ArgumentException($"The delegate must return void, Task, Task<T>, ValueTask or ValueTask<T>, but it returns '{returnType}'.", parameterName);
    }
}

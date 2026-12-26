using System.Collections;
using System.Reflection;
using System.Runtime.Loader;

namespace IconPacksGalleryProbe;

/// <summary>
/// 清理共享 Echoes 中属于即将卸载插件的静态缓存与语言切换订阅。
/// Echoes 0.5.0 的 TranslationProvider 用进程级静态字段保存文件提供器和 OnCultureChanged 订阅；
/// 当插件只编译引用 Echoes、运行时共享宿主默认加载上下文时，必须在卸载前移除这些引用。
/// Removes static Echoes state owned by the plugin being unloaded.
/// Echoes 0.5.0 keeps file providers and OnCultureChanged subscriptions in process-wide static fields;
/// when plugins compile against Echoes and share the host's default load context at runtime, those references
/// must be removed before the collectible context is unloaded.
/// </summary>
internal static class SharedEchoesCleanup
{
    private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>
    /// 释放指定加载上下文在共享 Echoes 中留下的引用。
    /// Releases references to the specified load context from the shared Echoes instance.
    /// </summary>
    /// <param name="context">
    /// 即将卸载的插件加载上下文。
    /// The plugin load context that is about to be unloaded.
    /// </param>
    /// <returns>
    /// 清理的提供器与事件订阅数量。
    /// Number of provider and event-subscription entries removed.
    /// </returns>
    public static int Release(AssemblyLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var echoesAssembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(static assembly => string.Equals(
                assembly.GetName().Name,
                "Echoes",
                StringComparison.OrdinalIgnoreCase)
                && AssemblyLoadContext.GetLoadContext(assembly) == AssemblyLoadContext.Default);
        var providerType = echoesAssembly?.GetType("Echoes.TranslationProvider", throwOnError: false);
        return providerType is null ? 0 : ReleaseCore(providerType, context);
    }

    internal static int ReleaseCore(Type providerType, AssemblyLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(providerType);
        ArgumentNullException.ThrowIfNull(context);

        var removed = 0;
        var removedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var providersField = providerType.GetField("_providers", StaticFields);
        if (providersField?.GetValue(null) is IEnumerable providers)
        {
            var keys = new List<object>();
            foreach (var pair in providers)
            {
                var pairType = pair?.GetType();
                var value = pairType?.GetProperty("Value")?.GetValue(pair);
                if (value is null || !BelongsTo(value, context))
                {
                    continue;
                }

                if (pairType?.GetProperty("Key")?.GetValue(pair) is { } key)
                {
                    keys.Add(key);
                    if (key is string file)
                    {
                        removedFiles.Add(file);
                    }
                }
            }

            if (keys.Count > 0)
            {
                var dictionaryType = providers.GetType();
                var genericArguments = dictionaryType.GetGenericArguments();
                var tryRemove = genericArguments.Length == 2
                    ? dictionaryType.GetMethod("TryRemove", [genericArguments[0], genericArguments[1].MakeByRefType()])
                    : null;
                if (tryRemove is not null)
                {
                    foreach (var key in keys)
                    {
                        var arguments = new object?[] { key, null };
                        if (tryRemove.Invoke(providers, arguments) is true)
                        {
                            removed++;
                        }
                    }
                }
            }
        }

        var eventField = providerType.GetField("OnCultureChanged", StaticFields);
        if (eventField?.GetValue(null) is Delegate handlers)
        {
            // 通过事件自身的 remove 访问器逐项退订，以保留并发添加的订阅。
            // Use the event accessor to preserve concurrent subscriptions.
            var remove = providerType.GetEvent("OnCultureChanged", StaticFields)?.GetRemoveMethod(true);
            if (remove is not null)
            {
                foreach (var handler in handlers.GetInvocationList())
                {
                    if (!HandlerBelongsTo(handler, context, removedFiles))
                        continue;
                    remove.Invoke(null, [handler]);
                    removed++;
                }
            }
        }

        return removed;
    }

    private static bool BelongsTo(object value, AssemblyLoadContext context)
    {
        foreach (var field in value.GetType().GetFields(InstanceFields))
        {
            if (field.GetValue(value) is Assembly assembly && IsInContext(assembly, context))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HandlerBelongsTo(
        Delegate handler,
        AssemblyLoadContext context,
        HashSet<string> removedFiles)
    {
        if (IsInContext(handler.Method.Module.Assembly, context) ||
            (handler.Target is { } target && IsInContext(target.GetType().Assembly, context)))
            return true;

        if (handler.Target is null)
        {
            return false;
        }

        var targetType = handler.Target.GetType();
        foreach (var field in targetType.GetFields(InstanceFields))
        {
            var value = field.GetValue(handler.Target);
            if (value is Assembly assembly && IsInContext(assembly, context))
            {
                return true;
            }

            if (value is string file
                && removedFiles.Contains(file)
                && field.Name.Contains("sourceFile", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.Equals(targetType.FullName, "Echoes.TranslationUnit", StringComparison.Ordinal)
            && targetType.GetProperty("SourceFile")?.GetValue(handler.Target) is string sourceFile
            && removedFiles.Contains(sourceFile))
        {
            return true;
        }

        return false;
    }

    private static bool IsInContext(Assembly assembly, AssemblyLoadContext context) =>
        AssemblyLoadContext.GetLoadContext(assembly) == context;
}

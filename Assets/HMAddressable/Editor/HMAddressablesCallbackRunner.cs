using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;

namespace HM.Editor
{
    /// <summary>发现并顺序执行扩展回调，同一操作内复用实现类的实例。</summary>
    internal sealed class HMAddressablesCallbackRunner
    {
        private readonly Dictionary<Type, IOrderedCallback> _instances = new Dictionary<Type, IOrderedCallback>();

        /// <summary>准备当前阶段的全部实例和顺序，再依次调用；任何失败都会停止该阶段。</summary>
        internal void Invoke<T>(string stage, Action<T> invoke) where T : class, IOrderedCallback
        {
            var callbacks = new List<(Type type, T callback, int order)>();
            foreach (var type in TypeCache.GetTypesDerivedFrom<T>())
            {
                if (type.IsInterface || type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                try
                {
                    if (!type.IsClass || typeof(UnityEngine.Object).IsAssignableFrom(type) ||
                        type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        throw new InvalidOperationException("回调实现必须是具有公共无参构造函数的普通 C# 类。");
                    }

                    if (!_instances.TryGetValue(type, out var instance))
                    {
                        instance = (IOrderedCallback)Activator.CreateInstance(type);
                        _instances.Add(type, instance);
                    }

                    var callback = (T)instance;
                    callbacks.Add((type, callback, callback.callbackOrder));
                }
                catch (Exception exception)
                {
                    throw CreateCallbackException(stage, type, exception);
                }
            }

            // 先比较权重，再按程序集和类型名排序，不依赖 TypeCache 的枚举顺序。
            callbacks.Sort((left, right) =>
            {
                int comparison = left.order.CompareTo(right.order);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = StringComparer.Ordinal.Compare(left.type.Assembly.GetName().Name,
                    right.type.Assembly.GetName().Name);
                return comparison != 0
                    ? comparison
                    : StringComparer.Ordinal.Compare(left.type.FullName, right.type.FullName);
            });

            foreach (var callback in callbacks)
            {
                try
                {
                    invoke(callback.callback);
                }
                catch (Exception exception)
                {
                    throw CreateCallbackException(stage, callback.type, exception);
                }
            }
        }

        private static Exception CreateCallbackException(string stage, Type type, Exception exception)
        {
            // 构造函数经反射调用时解开外层异常，同时保留取消语义及原始异常。
            if (exception is TargetInvocationException invocationException && invocationException.InnerException != null)
            {
                exception = invocationException.InnerException;
            }

            string message = $"HMAA {stage}回调失败：{type.FullName}（{type.Assembly.GetName().Name}）。{exception.Message}";
            if (exception is OperationCanceledException canceledException)
            {
                return new OperationCanceledException(message, canceledException, canceledException.CancellationToken);
            }

            return new InvalidOperationException(message, exception);
        }
    }
}

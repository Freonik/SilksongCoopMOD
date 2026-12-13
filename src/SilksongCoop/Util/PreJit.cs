using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SilksongCoop.Util;

/// <summary>
/// Compila por adelantado, en otro hilo y con el juego en el menú, el código del mod. Cada método se compila la primera vez
/// que corre: al unirse o en la primera sala corrían de golpe cientos por primera vez y el cuadro duraba 100–200 ms (el
/// chat, el resumen o el HUD tardaban 5–30 ms solo esa vez). Compilar no ejecuta nada del mod: solo prepara el código.
/// Los métodos genéricos sin tipos concretos no se pueden preparar y se compilan como siempre.
/// </summary>
internal static class PreJit {
    private static int _started;

    public static void Start() {
        if (Interlocked.Exchange(ref _started, 1) != 0) {
            return;
        }

        var thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "SilksongCoop prejit" };
        thread.Start();
    }

    private static void Run() {
        var watch = Stopwatch.StartNew();
        int compiled = 0, failed = 0;
        Type[] types;
        try {
            types = typeof(PreJit).Assembly.GetTypes();
        } catch (ReflectionTypeLoadException e) {
            types = e.Types;
        }

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
                                 BindingFlags.DeclaredOnly;
        foreach (var type in types) {
            if (type == null || type.ContainsGenericParameters) {
                continue;
            }

            MethodBase[] methods;
            try {
                var declared = type.GetMethods(all);
                var constructors = type.GetConstructors(all);
                methods = new MethodBase[declared.Length + constructors.Length];
                declared.CopyTo(methods, 0);
                constructors.CopyTo(methods, declared.Length);
            } catch (Exception) {
                failed++;
                continue;
            }

            foreach (var method in methods) {
                // Los constructores estáticos no: prepararlos es fácil de confundir con correrlos, y corren una vez
                if (method.IsAbstract || method.ContainsGenericParameters || method.IsStatic && method.IsConstructor ||
                    (method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0 ||
                    method.GetMethodBody() == null) {
                    continue;
                }

                try {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    method.MethodHandle.GetFunctionPointer();
                    compiled++;
                } catch (Exception) {
                    // Un método que toca un tipo que falta en esta versión del juego: se compila (y falla) como siempre
                    failed++;
                }
            }
        }

        var ms = watch.ElapsedMilliseconds;
        MainThread.Post(() => Log.Info($"Código del mod compilado por adelantado: {compiled} métodos en {ms} ms ({failed} no se pudieron)"));
    }
}

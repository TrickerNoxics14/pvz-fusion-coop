using System;
using System.Linq;
using System.Reflection;

namespace FusionMP.Core.Tests
{
    public static class TestRunner
    {
        public static int Main(string[] args)
        {
            var filter = args.Length > 0 ? args[0] : null;
            int run = 0, failed = 0;
            var classes = typeof(TestRunner).Assembly.GetTypes()
                .Where(t => t.IsPublic && t.IsAbstract && t.IsSealed) // public static
                .OrderBy(t => t.FullName, StringComparer.Ordinal);
            foreach (var type in classes)
            {
                var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                    .OrderBy(m => m.Name, StringComparer.Ordinal);
                foreach (var m in methods)
                {
                    var name = $"{type.Name}.{m.Name}";
                    if (filter != null && !name.Contains(filter, StringComparison.Ordinal)) continue;
                    run++;
                    try
                    {
                        m.Invoke(null, null);
                        Console.WriteLine($"PASS {name}");
                    }
                    catch (Exception e)
                    {
                        failed++;
                        var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                        Console.WriteLine($"FAIL {name}: {inner.Message}");
                    }
                }
            }
            if (run == 0)
            {
                Console.WriteLine("NO TESTS RUN" + (filter == null ? "" : $" (nothing matches \"{filter}\")"));
                return 1;
            }
            Console.WriteLine(failed == 0 ? $"ALL OK ({run} tests)" : $"{failed} FAILED");
            return failed == 0 ? 0 : 1;
        }
    }
}

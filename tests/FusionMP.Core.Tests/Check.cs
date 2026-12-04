using System;
using System.Collections.Generic;

namespace FusionMP.Core.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public sealed class CheckFailedException : Exception
    {
        public CheckFailedException(string message) : base(message) { }
    }

    public static class Check
    {
        public static void Equal<T>(T expected, T actual, string? what = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new CheckFailedException($"{(what == null ? "" : what + ": ")}expected <{expected}> but was <{actual}>");
        }

        public static void True(bool condition, string message)
        {
            if (!condition) throw new CheckFailedException(message);
        }

        public static TEx Throws<TEx>(Action action) where TEx : Exception
        {
            try { action(); }
            catch (TEx ex) { return ex; }
            catch (Exception ex)
            {
                throw new CheckFailedException($"expected {typeof(TEx).Name} but {ex.GetType().Name} was thrown: {ex.Message}");
            }
            throw new CheckFailedException($"expected {typeof(TEx).Name} but nothing was thrown");
        }

        public static void Within(double expected, double actual, double tol)
        {
            if (double.IsNaN(actual) || Math.Abs(expected - actual) > tol)
                throw new CheckFailedException($"expected <{expected}> within {tol} but was <{actual}>");
        }
    }
}

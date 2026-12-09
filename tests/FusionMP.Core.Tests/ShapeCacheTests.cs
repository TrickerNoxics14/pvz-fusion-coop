using System;
using FusionMP.Core.Util;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Start-up work 2026-12-08: Harmony built a new delegate type (a one-type assembly, ~9 ms) for every game hook, 3.8 s
    /// of Fusion+'s start. Types with the same return type, argument types and calling convention come out the same, so
    /// they are built once. These pin that only an exact match is reused.
    /// </summary>
    public static class ShapeCacheTests
    {
        static readonly Type P = typeof(IntPtr);

        [Test]
        public static void ShapeCache_SameShape_IsReused()
        {
            var c = new ShapeCache<string>();
            Check.True(!c.TryGet(typeof(void), new[] { P, P }, 2, out _), "empty");
            c.Add(typeof(void), new[] { P, P }, 2, "A");
            Check.True(c.TryGet(typeof(void), new[] { P, P }, 2, out var v), "same shape found");
            Check.Equal("A", v);
            Check.Equal(1, c.Hits);
            Check.Equal(1, c.Misses);
        }

        [Test]
        public static void ShapeCache_AnyDifference_IsNotReused()
        {
            var c = new ShapeCache<string>();
            c.Add(typeof(void), new[] { P, typeof(int) }, 2, "A");
            Check.True(!c.TryGet(typeof(int), new[] { P, typeof(int) }, 2, out _), "other return type");
            Check.True(!c.TryGet(typeof(void), new[] { typeof(int), P }, 2, out _), "other argument order");
            Check.True(!c.TryGet(typeof(void), new[] { P }, 2, out _), "fewer arguments");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int), P }, 2, out _), "more arguments");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int) }, null, out _), "no calling convention");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int) }, 3, out _), "other calling convention");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int).MakeByRefType() }, 2, out _), "by-ref argument");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int).MakePointerType() }, 2, out _), "pointer argument");
            Check.True(c.TryGet(typeof(void), new[] { P, typeof(int) }, 2, out _), "the exact shape still found");
        }

        [Test]
        public static void ShapeCache_KeepsItsOwnCopyOfTheArguments()
        {
            var c = new ShapeCache<string>();
            var args = new[] { P, P };
            c.Add(typeof(void), args, null, "A");
            args[1] = typeof(int);   // the caller reuses its array
            Check.True(c.TryGet(typeof(void), new[] { P, P }, null, out _), "the stored shape did not change");
            Check.True(!c.TryGet(typeof(void), new[] { P, typeof(int) }, null, out _), "the changed array is another shape");
        }

        [Test]
        public static void ShapeCache_FirstOneStays()
        {
            var c = new ShapeCache<string>();
            c.Add(typeof(void), new[] { P }, 2, "first");
            c.Add(typeof(void), new[] { P }, 2, "second");
            Check.True(c.TryGet(typeof(void), new[] { P }, 2, out var v), "found");
            Check.Equal("first", v);
            Check.Equal(1, c.Count);
        }

        [Test]
        public static void ShapeCache_NoArguments_IsAShapeToo()
        {
            var c = new ShapeCache<string>();
            c.Add(typeof(int), Type.EmptyTypes, 2, "A");
            Check.True(c.TryGet(typeof(int), new Type[0], 2, out var v), "found");
            Check.Equal("A", v);
        }
    }
}

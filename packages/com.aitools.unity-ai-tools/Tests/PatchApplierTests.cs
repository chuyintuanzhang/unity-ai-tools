using NUnit.Framework;

namespace UnityAiTools.Tests
{
    /// <summary>纯逻辑单测：补丁应用器（EditMode）。</summary>
    public class PatchApplierTests
    {
        [Test]
        public void Apply_SimpleModify()
        {
            string src = "line1\nline2\nline3\n";
            string patch = "@@ -1,3 +1,3 @@\n line1\n-line2\n+LINE2\n line3\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("line1\nLINE2\nline3\n", r.Applied);
            Assert.AreEqual(1, r.Added);
            Assert.AreEqual(1, r.Removed);
        }

        [Test]
        public void Apply_InsertAtTop()
        {
            string src = "a\nb\n";
            string patch = "@@ -1,0 +1,2 @@\n+x\n+y\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("x\ny\na\nb\n", r.Applied);
        }

        [Test]
        public void Apply_AppendAtEnd()
        {
            string src = "a\nb\n";
            string patch = "@@ -2,1 +2,2 @@\n b\n+c\n";
            // 尾部追加也可以写成上下文方式
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("a\nb\nc\n", r.Applied);
        }

        [Test]
        public void Apply_ContextMismatch_FailsAndNoOutput()
        {
            string src = "a\nb\nzzz\n";
            string patch = "@@ -1,3 +1,3 @@\n a\n-b\n+BB\n qqq\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsFalse(r.Ok);
            Assert.IsNotNull(r.Error);
        }

        [Test]
        public void Apply_NoTrailingNewline()
        {
            string src = "a\nb";
            string patch = "@@ -1,2 +1,2 @@\n a\n-b\n+B\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("a\nB", r.Applied);
        }

        [Test]
        public void Apply_EmptyFileInsert()
        {
            string src = "";
            string patch = "@@ -0,0 +1,2 @@\n+first\n+second\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("first\nsecond\n", r.Applied);
        }

        [Test]
        public void Apply_MultiHunk()
        {
            string src = "1\n2\n3\n4\n5\n";
            string patch = "@@ -1,2 +1,2 @@\n 1\n-2\n+TWO\n@@ -4,1 +4,1 @@\n 4\n-4\n+FOUR\n";
            var r = PatchApplier.Apply(src, patch);
            Assert.IsTrue(r.Ok, r.Error);
            Assert.AreEqual("1\nTWO\n3\nFOUR\n5\n", r.Applied);
            Assert.AreEqual(2, r.HunkCount);
        }
    }
}

using System.Reflection;
using NUnit.Framework;

namespace PhotoToPose.Editor.Tests
{
    public class EnvironmentTests
    {
        [Test]
        public void EditorAssemblyContainsPoseEstimator()
        {
            var assembly = Assembly.Load("PhotoToPose.Editor");
            Assert.That(assembly.GetType("PhotoToPose.Editor.PoseEstimator"), Is.Not.Null);
        }
    }
}

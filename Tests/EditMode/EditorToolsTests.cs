using System.Linq;
using System.Xml.Linq;
using GameCore.Services.Editor;
using NUnit.Framework;

namespace GameCore.Services.Tests
{
    public sealed class EditorToolsTests
    {
        [Test]
        public void DefinesFollowTheInstalledSdks()
        {
            string[] added = SdkDefines.Apply(new[] { "MY_GAME" }, name => name == "AppsFlyer" || name == "Firebase.App");
            CollectionAssert.AreEqual(new[] { "MY_GAME", "GAMECORE_SDK_APPSFLYER" }, added);
            CollectionAssert.AreEqual(new[] { "MY_GAME" }, SdkDefines.Apply(added, _ => false));
            CollectionAssert.AreEqual(added, SdkDefines.Apply(added, name => name == "AppsFlyer"), "no duplicates");
        }

        [Test]
        public void CollectionIsOffInTheManifestUntilConsent()
        {
            XNamespace android = "http://schemas.android.com/apk/res/android";
            var manifest = XDocument.Parse("<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\"><application>"
                + "<meta-data android:name=\"a\" android:value=\"true\"/><meta-data android:name=\"keep\" android:value=\"1\"/></application></manifest>");
            CollectionDefaults.SetOff(manifest, new[] { "a", "b" });
            var values = manifest.Root.Element("application").Elements("meta-data").ToDictionary(e => (string)e.Attribute(android + "name"), e => (string)e.Attribute(android + "value"));
            Assert.AreEqual(3, values.Count);
            Assert.AreEqual(("false", "false", "1"), (values["a"], values["b"], values["keep"]));
        }
    }
}

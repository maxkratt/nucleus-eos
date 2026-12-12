using System.IO;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Nucleus.Integrations.EOS.PlayEveryWare.Editor
{
    /// <summary>
    /// Corrects the Gradle files PlayEveryWare's EOS plugin 6.2.0 adds to Android builds, so they build with the Gradle version Unity 6.6 ships.
    /// </summary>
    /// <remarks>
    /// The assembly definition compiles this for plugin 6.2.0 alone, so a later version that builds by itself is left as it is.
    /// The plugin copies its Gradle module into Assets again on every build, so the module is corrected in the generated Gradle project instead.
    /// </remarks>
    public class PlayEveryWareAndroidBuildCorrector : IPreprocessBuildWithReport, IPostGenerateGradleAndroidProject
    {
        /// <inheritdoc/>
        /// <remarks>The plugin creates its Gradle properties in a build callback of order 1, so this runs after it.</remarks>
        public int callbackOrder => 2;
        /// <summary>
        /// The path of the project's Gradle properties template, inside the Assets folder.
        /// </summary>
        private const string GradlePropertiesPath = "Plugins/Android/gradleTemplate.properties";
        /// <summary>
        /// The streaming assets entry as the plugin writes it, which Unity rejects.
        /// </summary>
        private const string RejectedStreamingAssetsEntry = "unityStreamingAssets=.unity3d**STREAMING_ASSETS**";
        /// <summary>
        /// The streaming assets entry Unity requires.
        /// </summary>
        private const string RequiredStreamingAssetsEntry = "unityStreamingAssets=**STREAMING_ASSETS**";
        /// <summary>
        /// The plugin's module folder inside the generated unityLibrary project.
        /// </summary>
        private const string ModuleFolderName = "eos_dependencies.androidlib";
        /// <summary>
        /// The package attribute of the module's manifest, which the build file's namespace replaces.
        /// </summary>
        private const string ManifestPackageAttribute = "package=\"com.pew.eos_dependencies\"";
        /// <summary>
        /// The name every core library desugaring entry in a Gradle build file starts with.
        /// </summary>
        private const string DesugaringEntryName = "coreLibraryDesugaring";
        /// <summary>
        /// The module's build file, with the plugin's own dependencies and the SDK versions Unity builds with.
        /// </summary>
        /// <remarks>The plugin's own file uses the <c>jcenter()</c> repository, which Gradle 9 removed, and declares no namespace.</remarks>
        private const string ModuleBuildFileText = @"apply plugin: 'com.android.library'

android {
    namespace 'com.pew.eos_dependencies'
    compileSdk project.property('unity.compileSdkVersion').toInteger()
    buildToolsVersion project.property('unity.buildToolsVersion')

    sourceSets {
        main {
            manifest.srcFile 'AndroidManifest.xml'
            res.srcDirs = ['res']
        }
    }

    defaultConfig {
        minSdk project.property('unity.minSdkVersion').toInteger()
    }
}

dependencies {
    implementation 'androidx.appcompat:appcompat:1.5.1'
    implementation 'androidx.constraintlayout:constraintlayout:2.1.4'
    implementation 'androidx.security:security-crypto:1.0.0'
    implementation 'androidx.browser:browser:1.4.0'
}
";
        /// <summary>
        /// The launcher build file text that turns on core library desugaring, which the EOS SDK requires.
        /// </summary>
        private const string DesugaringText = @"

android {
    compileOptions {
        coreLibraryDesugaringEnabled true
    }
}

dependencies {
    coreLibraryDesugaring 'com.android.tools:desugar_jdk_libs:2.1.2'
}
";

        /// <summary>
        /// Corrects the streaming assets entry of the project's Gradle properties template before Unity checks it.
        /// </summary>
        /// <param name="report">The report of the build that is starting.</param>
        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform is not BuildTarget.Android)
                return;

            string gradlePropertiesPath = Path.Combine(Application.dataPath, GradlePropertiesPath);

            if (!File.Exists(gradlePropertiesPath))
                return;

            string gradlePropertiesText = File.ReadAllText(gradlePropertiesPath);

            if (gradlePropertiesText.Contains(RejectedStreamingAssetsEntry))
                File.WriteAllText(gradlePropertiesPath, gradlePropertiesText.Replace(RejectedStreamingAssetsEntry, RequiredStreamingAssetsEntry));
        }

        /// <summary>
        /// Replaces the plugin module's build file and turns on core library desugaring in the launcher.
        /// </summary>
        /// <param name="path">The path of the generated unityLibrary project.</param>
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string modulePath = Path.Combine(path, ModuleFolderName);

            if (!Directory.Exists(modulePath))
                return;

            File.WriteAllText(Path.Combine(modulePath, "build.gradle"), ModuleBuildFileText);

            string manifestPath = Path.Combine(modulePath, "AndroidManifest.xml");
            File.WriteAllText(manifestPath, File.ReadAllText(manifestPath).Replace(ManifestPackageAttribute, ""));

            string launcherBuildFilePath = Path.Combine(path, "..", "launcher", "build.gradle");

            // The game's own launcher template may already turn it on, and an incremental build can keep the file this extended before.
            if (!File.ReadAllText(launcherBuildFilePath).Contains(DesugaringEntryName))
                File.AppendAllText(launcherBuildFilePath, DesugaringText);
        }
    }
}

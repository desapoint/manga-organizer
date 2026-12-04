pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositories {
        google()
        mavenCentral()
        maven("https://jitpack.io") {
            content { includeModule("com.github.keiyoushi", "extensions-lib") }
        }
    }
}

rootProject.name = "YomiServerMihonExtension"

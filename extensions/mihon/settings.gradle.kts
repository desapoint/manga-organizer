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
            content {
                includeModule("com.github.keiyoushi", "extensions-lib")
                includeModule("com.github.mihonapp", "injekt")
            }
        }
    }
}

rootProject.name = "YomiServerMihonExtension"

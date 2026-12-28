plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "dev.wanwei.androidlab"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    testBuildType = "preview"
    defaultConfig {
        applicationId = "dev.wanwei.androidlab"
        minSdk = 26
        targetSdk = 36
        versionCode = 17
        versionName = "0.5.0"
        manifestPlaceholders["labVisible"] = "false"
        testInstrumentationRunner = "dev.wanwei.androidlab.PreviewLoopback"
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures { buildConfig = true }
    buildTypes {
        getByName("debug") { manifestPlaceholders["labVisible"] = "true" }
        release { isMinifyEnabled = false }
        // Local upgrades keep the existing certificate while excluding debug-only
        // components, run-as access and USB preauthorization from the preview APK.
        create("preview") {
            initWith(getByName("release"))
            signingConfig = signingConfigs.getByName("debug")
            isDebuggable = false
        }
    }
}
kotlin { jvmToolchain(17) }

dependencies {
    implementation("com.google.zxing:core:3.5.4")
    testImplementation("junit:junit:4.13.2")
}

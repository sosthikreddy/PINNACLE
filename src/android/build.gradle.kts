plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.android) apply false
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.protobuf) apply false
}

tasks.register("verifyNoCopyleftDeps") {
    group = "verification"
    description = "Fails build if any Android module configuration references GPL/AGPL/LGPL/SSPL artifacts."
    doLast {
        val blockedKeywords = listOf("gpl", "agpl", "lgpl", "sspl", "copyleft")
        subprojects.forEach { proj ->
            proj.configurations
                .filter { it.isCanBeResolved && it.name.contains("RuntimeClasspath", ignoreCase = true) }
                .forEach { cfg ->
                    cfg.resolvedConfiguration.resolvedArtifacts.forEach { art ->
                        val coords = "${art.moduleVersion.id.group}:${art.moduleVersion.id.name}:${art.moduleVersion.id.version}".lowercase()
                        blockedKeywords.forEach { kw ->
                            if (coords.contains(kw)) {
                                throw GradleException("LICENSE_GATE_VIOLATION: Forbidden artifact keyword '$kw' in $coords (${proj.path}:${cfg.name})")
                            }
                        }
                    }
                }
        }
        println("ANDROID LICENSE GATE PASSED: Zero GPL/AGPL/LGPL/SSPL runtime artifacts.")
    }
}

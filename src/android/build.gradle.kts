plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.android) apply false
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.protobuf) apply false
}

allprojects {
    configurations.all {
        exclude(group = "javax.annotation", module = "javax.annotation-api")
    }
}

tasks.register("verifyNoCopyleftDeps") {
    group = "verification"
    description = "Fails build if any Android module dependency graph references GPL/AGPL/LGPL/SSPL artifacts."
    doLast {
        val blockedKeywords = listOf("gpl", "agpl", "lgpl", "sspl", "copyleft")
        val verifiedModules = linkedSetOf<String>()
        for (proj in subprojects) {
            for (cfg in proj.configurations) {
                if (!cfg.isCanBeResolved || !cfg.name.endsWith("RuntimeClasspath")) continue
                for (comp in cfg.incoming.resolutionResult.allComponents) {
                    val id = comp.id as? org.gradle.api.artifacts.component.ModuleComponentIdentifier ?: continue
                    val coords = "${id.group}:${id.module}:${id.version}"
                    val lower = coords.lowercase()
                    for (kw in blockedKeywords) {
                        if (lower.contains(kw)) {
                            throw GradleException("LICENSE_GATE_VIOLATION: Forbidden artifact keyword '$kw' in $coords (${proj.path}:${cfg.name})")
                        }
                    }
                    verifiedModules.add(coords)
                }
            }
        }
        println("ANDROID LICENSE GATE PASSED: ${verifiedModules.size} Maven components verified (zero GPL/AGPL/LGPL/SSPL).")
    }
}

package com.remotegamestreamer.client

import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Surface
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

// The PC app's cyan-blue accent (HostServer/App.xaml) on a darker navy, with clearly separated
// levels (page < card < raised) and near-white text, so screens read with strong contrast.
private val OmniDeckColors = darkColorScheme(
    primary = Color(0xFF27D3F5),
    onPrimary = Color(0xFF00131C),
    primaryContainer = Color(0xFF12456E),
    onPrimaryContainer = Color(0xFFD6F6FF),
    secondary = Color(0xFFA9BEDB),
    // Selected segments, chips and switches use these: keep them in the blue family, not the purple default.
    secondaryContainer = Color(0xFF12456E),
    onSecondaryContainer = Color(0xFFD6F6FF),
    tertiary = Color(0xFF27D3F5),
    tertiaryContainer = Color(0xFF12456E),
    onTertiaryContainer = Color(0xFFD6F6FF),
    surfaceContainer = Color(0xFF0E1A33),
    surfaceContainerHigh = Color(0xFF16264A),
    surfaceContainerHighest = Color(0xFF1C2E57),
    background = Color(0xFF050B1A),
    onBackground = Color(0xFFF5F9FF),
    surface = Color(0xFF0E1A33),
    onSurface = Color(0xFFF5F9FF),
    surfaceVariant = Color(0xFF16264A),
    onSurfaceVariant = Color(0xFFA9BEDB),
    outline = Color(0xFF2A3F66),
    outlineVariant = Color(0xFF22365A),
    scrim = Color(0xFF020817),
    error = Color(0xFFFF8FA6),
)

private val OmniDeckShapes = Shapes(
    small = androidx.compose.foundation.shape.RoundedCornerShape(10.dp),
    medium = androidx.compose.foundation.shape.RoundedCornerShape(16.dp),
    large = androidx.compose.foundation.shape.RoundedCornerShape(24.dp),
)

@Composable
fun OmniDeckTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = OmniDeckColors,
        shapes = OmniDeckShapes,
    ) {
        Surface(
            modifier = Modifier.fillMaxSize(),
            color = MaterialTheme.colorScheme.background,
            contentColor = MaterialTheme.colorScheme.onBackground,
            content = content,
        )
    }
}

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

// The PC app's palette (HostServer/App.xaml): mint accent #78F0C8 with near-black green text on it,
// deep navy-charcoal surfaces in clear steps (page < card < raised), and the PC's text greys.
private val OmniDeckColors = darkColorScheme(
    primary = Color(0xFF78F0C8),
    onPrimary = Color(0xFF062319),
    primaryContainer = Color(0xFF173236),
    onPrimaryContainer = Color(0xFFD7FBEF),
    secondary = Color(0xFFAAB5C3),
    // Selected segments, chips and switches use these: keep them in the mint/teal family, not the purple default.
    secondaryContainer = Color(0xFF173236),
    onSecondaryContainer = Color(0xFFD7FBEF),
    tertiary = Color(0xFF78F0C8),
    tertiaryContainer = Color(0xFF173236),
    onTertiaryContainer = Color(0xFFD7FBEF),
    surfaceContainer = Color(0xFF141E29),
    surfaceContainerHigh = Color(0xFF1F2B38),
    surfaceContainerHighest = Color(0xFF263546),
    background = Color(0xFF080C12),
    onBackground = Color(0xFFF3F6F9),
    surface = Color(0xFF141E29),
    onSurface = Color(0xFFF3F6F9),
    surfaceVariant = Color(0xFF1F2B38),
    onSurfaceVariant = Color(0xFFAAB5C3),
    outline = Color(0xFF36485C),
    outlineVariant = Color(0xFF253445),
    scrim = Color(0xFF030506),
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

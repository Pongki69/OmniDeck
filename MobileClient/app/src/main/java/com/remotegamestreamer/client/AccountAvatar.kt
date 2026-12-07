package com.remotegamestreamer.client

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.remotegamestreamer.client.cloud.AccountUser
import com.remotegamestreamer.client.cloud.CloudAccount

/**
 * The signed-in account's Google picture in a circle with a thin accent ring, so it's clear whose account this is.
 * Shows the name's first letter until the picture is ready, and keeps it when there is none.
 */
@Composable
fun AccountAvatar(account: CloudAccount, user: AccountUser, size: Dp, modifier: Modifier = Modifier) {
    var picture by remember(user.uid) { mutableStateOf<Bitmap?>(account.cachedAvatar()) }
    LaunchedEffect(user.uid) { account.avatar()?.let { picture = it } }
    val name = user.displayName ?: user.email
    Box(
        modifier.size(size).clip(CircleShape)
            .background(Brush.linearGradient(listOf(MaterialTheme.colorScheme.primary, Color(0xFF1F6F8B))))
            .border(1.5.dp, MaterialTheme.colorScheme.primary.copy(alpha = .6f), CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        val shown = picture
        if (shown != null) {
            Image(shown.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize().clip(CircleShape))
        } else {
            Text(name.take(1).uppercase(), color = MaterialTheme.colorScheme.onPrimary, fontWeight = FontWeight.Bold,
                fontSize = (size.value * .4f).sp)
        }
    }
}

package io.nekohasekai.sfa.simple

import android.animation.ValueAnimator
import android.os.Build
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.res.stringResource
import io.nekohasekai.sfa.R
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.nekohasekai.sfa.constant.Status
import kotlin.math.abs
import kotlin.math.exp
import kotlinx.coroutines.isActive

/** The launcher icon and this rotor share the same sixteen swept fan blades. */
@Composable
fun AirFilterTurbine(
    modifier: Modifier = Modifier,
    rotation: () -> Float = { 0f },
    running: Boolean = false,
    pending: Boolean = false,
) {
    Canvas(modifier) {
        val c = center
        val r = size.minDimension / 2f
        val signal = when { pending -> Color(0xFFFFC78A); running -> Color(0xFF76DFD2); else -> Color(0xFF6F91AC) }
        drawCircle(Brush.radialGradient(listOf(Color(0xFF657E96), Color(0xFF172C43), Color(0xFF09192B)), center = c, radius = r), r)
        drawCircle(Color(0xFFBCD0E0), r * .965f, style = Stroke(r * .012f))
        drawCircle(Color(0xFF3C526A), r * .905f, style = Stroke(r * .075f))
        drawCircle(Color(0xFF071523), r * .855f)
        repeat(48) { index ->
            rotate(index * 7.5f, c) {
                drawLine(Color(0xFF8196A9), Offset(c.x, c.y - r * .945f), Offset(c.x, c.y - r * .915f), strokeWidth = r * .008f, cap = StrokeCap.Round)
            }
        }
        drawArc(signal, -132f, 84f, false, topLeft = Offset(c.x - r * .988f, c.y - r * .988f), size = androidx.compose.ui.geometry.Size(r * 1.976f, r * 1.976f), style = Stroke(r * .024f, cap = StrokeCap.Round))
        rotate(rotation(), c) {
            repeat(16) { index ->
                rotate(index * 22.5f, c) {
                    val blade = Path().apply {
                        moveTo(c.x + r * .10f, c.y - r * .16f)
                        cubicTo(c.x + r * .12f, c.y - r * .40f, c.x + r * .32f, c.y - r * .71f, c.x + r * .40f, c.y - r * .77f)
                        cubicTo(c.x + r * .23f, c.y - r * .86f, c.x + r * .10f, c.y - r * .86f, c.x - r * .02f, c.y - r * .80f)
                        cubicTo(c.x - r * .17f, c.y - r * .61f, c.x - r * .21f, c.y - r * .33f, c.x - r * .08f, c.y - r * .17f)
                        close()
                    }
                    drawPath(blade, Brush.linearGradient(listOf(Color(0xFF203D56), Color(0xFFB7CAD7), Color(0xFF506F88)), start = Offset(c.x - r * .12f, c.y - r * .55f), end = Offset(c.x + r * .32f, c.y - r * .45f)))
                    drawPath(blade, Color(0xFFCCE0EB).copy(alpha = .24f), style = Stroke(r * .006f))
                }
            }
        }
        drawCircle(Brush.radialGradient(listOf(Color(0xFF91ABBF), Color(0xFF243E56), Color(0xFF071727)), center = Offset(c.x - r * .045f, c.y - r * .065f), radius = r * .32f), r * .205f)
        drawCircle(Color(0xFF9DB6C9), r * .205f, style = Stroke(r * .008f))
        // The power mark stays still, so the action remains readable while the fan spins.
        val powerR = r * .078f
        drawArc(signal, -50f, 280f, false, topLeft = Offset(c.x - powerR, c.y - powerR), size = androidx.compose.ui.geometry.Size(powerR * 2, powerR * 2), style = Stroke(r * .018f, cap = StrokeCap.Round))
        drawLine(signal, Offset(c.x, c.y - r * .105f), Offset(c.x, c.y - r * .015f), strokeWidth = r * .018f, cap = StrokeCap.Round)
    }
}

@Composable
fun AirFilterConnectButton(status: Status, enabled: Boolean, disabledHint: String, onClick: () -> Unit) {
    val angle = remember { mutableFloatStateOf(0f) }
    val velocity = remember { mutableFloatStateOf(0f) }
    val motionEnabled = Build.VERSION.SDK_INT < 26 || ValueAnimator.areAnimatorsEnabled()
    val active = status == Status.Started
    val pending = status == Status.Starting || status == Status.Stopping
    val state = when (status) {
        Status.Started -> stringResource(R.string.af_text_49)
        Status.Starting -> stringResource(R.string.af_text_50)
        Status.Stopping -> stringResource(R.string.af_text_51)
        Status.Stopped -> stringResource(R.string.af_text_52)
    }
    val accessibilityLabel = if (active) stringResource(R.string.af_disconnect_label) else stringResource(R.string.af_connect_label)
    LaunchedEffect(status, motionEnabled) {
        if (!motionEnabled) { velocity.floatValue = 0f; return@LaunchedEffect }
        val target = when (status) { Status.Started -> 145f; Status.Starting -> 65f; else -> 0f }
        if (target == 0f && abs(velocity.floatValue) < .1f) return@LaunchedEffect
        var lastFrame = withFrameNanos { it }
        while (isActive) {
            val frame = withFrameNanos { it }
            val dt = ((frame - lastFrame) / 1_000_000_000f).coerceIn(0f, .05f)
            lastFrame = frame
            val scale = coroutineContext[MotionDurationScale]?.scaleFactor ?: 1f
            if (scale == 0f) { velocity.floatValue = 0f; break }
            velocity.floatValue += (target - velocity.floatValue) * (1f - exp(-dt * 2.4f))
            angle.floatValue = (angle.floatValue + velocity.floatValue * dt / scale) % 360f
            if (target == 0f && abs(velocity.floatValue) < .1f) { velocity.floatValue = 0f; break }
        }
    }
    Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Box(
            Modifier.size(222.dp).clip(CircleShape)
                .clickable(enabled = enabled, role = Role.Button, onClickLabel = if (active) stringResource(R.string.af_text_53) else stringResource(R.string.af_text_54), onClick = onClick)
                .semantics {
                    contentDescription = accessibilityLabel
                    stateDescription = state
                },
        ) {
            AirFilterTurbine(Modifier.fillMaxSize(), rotation = { angle.floatValue }, running = active, pending = pending)
        }
        Text(state, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, color = Color(0xFFEAF2F8))
        Text(
            when { active -> stringResource(R.string.af_text_57); pending -> stringResource(R.string.af_text_58); !enabled -> disabledHint; else -> stringResource(R.string.af_text_59) },
            color = Color(0xFFABC1D3), style = MaterialTheme.typography.bodySmall,
        )
    }
}

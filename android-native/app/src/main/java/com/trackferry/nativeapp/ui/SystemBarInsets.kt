package com.trackferry.nativeapp.ui

import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.Dp

/**
 * 系统导航栏实际占的高度：手势导航只有一条细线，三键导航要高出一截。
 * 底部浮动标签栏会被它抬高，所以页面底部留白也要加上这一截，不然内容会被标签栏压住。
 */
@Composable
fun navBarBottom(): Dp = WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding()

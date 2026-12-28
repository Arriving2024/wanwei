package dev.wanwei.androidlab

import android.app.Activity
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.text.InputType
import android.view.*
import android.widget.*

/** Shared code-only layout so the hub has no remote fonts, WebViews, trackers or runtime UI dependencies. */
internal class HubScreen(private val host: Activity) {
    private val root = ScrollView(host)
    private val body = LinearLayout(host)
    val paper = Color.rgb(14,20,29)
    val panel = Color.rgb(26,36,49)
    val accent = Color.rgb(129,237,208)
    val ice = Color.rgb(146,200,255)
    val muted = Color.rgb(180,194,210)
    val ink = Color.rgb(16,41,35)
    val text = Color.rgb(245,247,251)
    val warn = Color.rgb(255,199,139)
    fun dp(size: Int) = (size * host.resources.displayMetrics.density + 0.5f).toInt()
    fun fill(height: Int = -2, top: Int = 0) = LinearLayout.LayoutParams(-1,height).apply { topMargin=dp(top) }
    fun bg(color: Int, radius: Int = 18) = GradientDrawable().apply {
        setColor(color); cornerRadius = dp(radius).toFloat()
    }

    init {
        root.setBackgroundColor(paper)
        root.isFillViewport = true
        body.orientation = LinearLayout.VERTICAL
        body.setPadding(dp(20),dp(22),dp(20),dp(32))
        val container = FrameLayout(host)
        container.addView(body, FrameLayout.LayoutParams(-1,-2,Gravity.CENTER_HORIZONTAL))
        root.addView(container)
        root.setOnApplyWindowInsetsListener { v,i ->
            if (Build.VERSION.SDK_INT >= 30) {
                val b = i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime())
                v.setPadding(b.left,b.top,b.right,b.bottom)
            } else {
                @Suppress("DEPRECATION")
                v.setPadding(i.systemWindowInsetLeft,i.systemWindowInsetTop,i.systemWindowInsetRight,i.systemWindowInsetBottom)
            }
            i
        }
        root.addOnLayoutChangeListener { _,l,_,r,_,_,_,_,_ ->
            val target = (r-l-root.paddingLeft-root.paddingRight).coerceIn(1,dp(620))
            if (body.layoutParams.width != target) body.layoutParams=FrameLayout.LayoutParams(target,-2,Gravity.CENTER_HORIZONTAL)
        }
        host.setContentView(root)
    }

    fun start(title: String, hint: String, tag: String = "附近收发"): LinearLayout {
        body.removeAllViews()
        root.scrollTo(0,0)
        val mark = label(body,"  万维    /    $tag",14,accent,true,0)
        mark.setCompoundDrawablesWithIntrinsicBounds(R.drawable.ic_wanwei,0,0,0)
        mark.gravity=Gravity.CENTER_VERTICAL
        label(body,title,28,text,true,14)
        if (hint.isNotBlank()) label(body,hint,15,muted,false,6)
        return body
    }

    fun card(parent: LinearLayout=body, gap: Int=18) = LinearLayout(host).apply {
        orientation=LinearLayout.VERTICAL
        background=bg(panel,22)
        setPadding(dp(18),dp(16),dp(18),dp(18))
        parent.addView(this,fill(top=gap))
    }

    fun label(parent: LinearLayout, value: String, size: Int=15, color: Int=muted, bold: Boolean=false, top: Int=8) =
        TextView(host).apply {
            textSize=size.toFloat()
            setTextColor(color)
            if (bold) typeface=Typeface.DEFAULT_BOLD
            text=value
            setLineSpacing(dp(2).toFloat(),1.06f)
            parent.addView(this,fill(top=top))
        }

    fun action(parent: LinearLayout, title: String, primary: Boolean=false, top: Int=12, click: ()->Unit) =
        Button(host).apply {
            isAllCaps=false; text=title
            textSize=16f
            isSaveEnabled=false
            setTextColor(if (primary) ink else this@HubScreen.text)
            typeface=Typeface.DEFAULT_BOLD
            setPadding(dp(12),dp(10),dp(12),dp(10))
            minHeight=dp(50)
            background=android.graphics.drawable.RippleDrawable(
                android.content.res.ColorStateList.valueOf(0x44728CA0),
                bg(if (primary) accent else Color.rgb(42,58,76),14),null)
            setOnClickListener { click() }
            parent.addView(this,fill(top=top))
        }

    fun input(parent: LinearLayout, placeholder: String, secret: Boolean=false) = EditText(host).apply {
        hint=placeholder
        setTextColor(this@HubScreen.text); setHintTextColor(muted)
        textSize=16f
        background=bg(paper,12)
        setPadding(dp(14),dp(14),dp(14),dp(14))
        setSingleLine(true)
        inputType=InputType.TYPE_CLASS_TEXT or if(secret) InputType.TYPE_TEXT_VARIATION_PASSWORD
            else InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
        isSaveEnabled=false
        importantForAutofill=View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS
        imeOptions=imeOptions or android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        parent.addView(this,fill(top=10))
    }
}

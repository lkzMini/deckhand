package com.deckhand.app

import android.content.Intent
import android.os.Bundle
import android.text.Editable
import android.text.TextWatcher
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import com.deckhand.app.core.ShareLogic

/**
 * Sends a link or text to the PC. Other apps can open it through the share menu, so it only fills in
 * the text; nothing is sent until the user taps a button.
 */
class ShareActivity : ScreenActivity(R.layout.activity_share, NavTab.PC, R.string.share_title) {
    private lateinit var input: EditText
    private lateinit var linkText: TextView
    private lateinit var openButton: Button
    private lateinit var copyButton: Button

    private val pc get() = deckhand.pc
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        input = findViewById(R.id.share_input)
        linkText = findViewById(R.id.share_link)
        openButton = findViewById(R.id.open_link_button)
        copyButton = findViewById(R.id.copy_text_button)
        if (savedInstanceState == null) {
            pc.clearMessage()
            if (intent.action == Intent.ACTION_SEND) {
                // Another app controls the size; anything over the limit cannot be sent anyway.
                val shared = intent.getCharSequenceExtra(Intent.EXTRA_TEXT) ?: ""
                input.setText(shared.take(ShareLogic.MAX_TEXT_LENGTH + 1).toString())
            }
        }
        input.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(text: CharSequence?, start: Int, count: Int, after: Int) = Unit

            override fun onTextChanged(text: CharSequence?, start: Int, before: Int, count: Int) = Unit

            override fun afterTextChanged(text: Editable?) {
                pc.clearMessage()
                render()
            }
        })
        openButton.setOnClickListener {
            val link = ShareLogic.findLink(input.text.toString()) ?: return@setOnClickListener
            send("/api/share/link", ShareLogic.linkBody(link), R.string.share_link_sent)
        }
        copyButton.setOnClickListener {
            val text = input.text.toString()
            if (ShareLogic.canCopy(text)) send("/api/share/text", ShareLogic.textBody(text), R.string.share_text_sent)
        }
    }

    override fun onScreenStarted() = pc.attach(onChanged)

    override fun onScreenStopped() {
        pc.detach(onChanged)
        if (isFinishing) pc.clearMessage()
    }

    private fun send(path: String, body: String, successResource: Int) =
        pc.command(KEY_SHARE, path, body, successMessage = getString(successResource), parsesState = false)

    private fun render() {
        val text = input.text.toString()
        val link = ShareLogic.findLink(text)
        val busy = KEY_SHARE in pc.busyKeys
        val tooLong = text.length > ShareLogic.MAX_TEXT_LENGTH
        linkText.visibility = if (link == null && !tooLong) View.GONE else View.VISIBLE
        linkText.text = when {
            tooLong -> getString(R.string.share_too_long, text.length, ShareLogic.MAX_TEXT_LENGTH)
            link != null -> getString(R.string.share_link_found, link)
            else -> null
        }
        openButton.isEnabled = link != null && !busy
        copyButton.isEnabled = ShareLogic.canCopy(text) && !busy
        val failure = pc.failure
        when {
            pc.message != null -> showBanner(pc.message, pc.messageIsError)
            failure != null -> showBanner(failure.message, isError = true)
            else -> showBanner(null, isError = false)
        }
    }

    companion object {
        private const val KEY_SHARE = "share"
    }
}

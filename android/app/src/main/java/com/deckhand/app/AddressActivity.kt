package com.deckhand.app

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.Switch
import android.widget.TextView
import com.deckhand.app.core.AddressValidation
import com.deckhand.app.core.ServerAddressParser
import com.deckhand.app.platform.DeckhandController

class AddressActivity : Activity() {
    private lateinit var controller: DeckhandController
    private lateinit var hostInput: EditText
    private lateinit var portInput: EditText
    private lateinit var errorText: TextView

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        controller = (application as DeckhandApplication).controller
        val session = controller.currentSession()
        if (session == null) {
            finish()
            return
        }

        setContentView(R.layout.activity_address)
        UiUtils.applyEdgeToEdge(this, findViewById(R.id.root))

        hostInput = findViewById(R.id.host_input)
        portInput = findViewById(R.id.port_input)
        errorText = findViewById(R.id.address_error)
        val saveButton: Button = findViewById(R.id.save_button)
        val cancelButton: Button = findViewById(R.id.cancel_button)

        val keepScreenOn = (application as DeckhandApplication).keepScreenOn
        findViewById<Switch>(R.id.keep_screen_on).apply {
            isChecked = keepScreenOn.enabled
            setOnCheckedChangeListener { _, checked ->
                keepScreenOn.enabled = checked
                keepScreenOn.apply(this@AddressActivity)
            }
        }

        if (savedInstanceState == null) {
            hostInput.setText(session.address.host)
            portInput.setText(session.address.port.toString())
        }

        saveButton.setOnClickListener { saveAddress() }
        cancelButton.setOnClickListener { finish() }
        findViewById<Button>(R.id.repair_button).setOnClickListener {
            controller.prepareFreshPairing()
            startActivity(Intent(this, PairingActivity::class.java))
        }
    }

    private fun saveAddress() {
        val address = when (
            val parsed = ServerAddressParser.parse(
                hostInput.text.toString(),
                portInput.text.toString(),
            )
        ) {
            is AddressValidation.Valid -> parsed.address
            is AddressValidation.Invalid -> {
                showError(parsed.message)
                return
            }
        }
        val error = controller.updateAddress(address)
        if (error != null) {
            showError(error)
        } else {
            finish()
        }
    }

    private fun showError(message: String) {
        errorText.visibility = View.VISIBLE
        errorText.text = message
    }
}

package com.deckhand.app

import com.deckhand.app.core.Texts
import android.app.Activity
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import com.deckhand.app.core.AddressValidation
import com.deckhand.app.core.PairingState
import com.deckhand.app.core.ServerAddress
import com.deckhand.app.core.ServerAddressParser
import com.deckhand.app.platform.ControllerListener
import com.deckhand.app.platform.DeckhandController

class PairingActivity : Activity(), ControllerListener {
    private lateinit var controller: DeckhandController
    private lateinit var hostInput: EditText
    private lateinit var portInput: EditText
    private lateinit var codeInput: EditText
    private lateinit var deviceNameInput: EditText
    private lateinit var repairWarning: TextView
    private lateinit var formContainer: LinearLayout
    private lateinit var fetchButton: Button
    private lateinit var pairingError: TextView
    private lateinit var progressContainer: LinearLayout
    private lateinit var progressText: TextView
    private lateinit var observeCancelButton: Button
    private lateinit var confirmContainer: LinearLayout
    private lateinit var confirmAddress: TextView
    private lateinit var fingerprintText: TextView
    private lateinit var confirmButton: Button
    private lateinit var confirmCancelButton: Button

    private var localError: String? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        controller = (application as DeckhandApplication).controller
        if (savedInstanceState == null) {
            controller.prepareFreshPairing()
        }

        setContentView(R.layout.activity_pairing)
        UiUtils.applyEdgeToEdge(this, findViewById(R.id.root))

        hostInput = findViewById(R.id.host_input)
        portInput = findViewById(R.id.port_input)
        codeInput = findViewById(R.id.code_input)
        deviceNameInput = findViewById(R.id.device_name_input)
        repairWarning = findViewById(R.id.repair_warning)
        formContainer = findViewById(R.id.form_container)
        fetchButton = findViewById(R.id.fetch_button)
        pairingError = findViewById(R.id.pairing_error)
        progressContainer = findViewById(R.id.pairing_progress_container)
        progressText = findViewById(R.id.pairing_progress_text)
        observeCancelButton = findViewById(R.id.observe_cancel_button)
        confirmContainer = findViewById(R.id.confirm_container)
        confirmAddress = findViewById(R.id.confirm_address)
        fingerprintText = findViewById(R.id.fingerprint_text)
        confirmButton = findViewById(R.id.confirm_button)
        confirmCancelButton = findViewById(R.id.confirm_cancel_button)

        val existing = controller.currentSession()
        val defaultHost = existing?.address?.host ?: ""
        val defaultPort = existing?.address?.port?.toString() ?: ServerAddress.DEFAULT_PORT.toString()
        val defaultName = existing?.deviceName
            ?: (Build.MODEL ?: "").trim().take(64).ifEmpty { Texts.get("pairing_activity.android_device") }

        if (savedInstanceState == null) {
            hostInput.setText(defaultHost)
            portInput.setText(defaultPort)
            deviceNameInput.setText(defaultName)
            codeInput.setText("")
        } else {
            hostInput.setText(savedInstanceState.getString(KEY_HOST, defaultHost))
            portInput.setText(savedInstanceState.getString(KEY_PORT, defaultPort))
            deviceNameInput.setText(savedInstanceState.getString(KEY_NAME, defaultName))
            // The one-time code is intentionally never restored or persisted.
            codeInput.setText("")
        }
        repairWarning.visibility = if (existing != null) View.VISIBLE else View.GONE

        fetchButton.setOnClickListener { submitObservation() }
        confirmButton.setOnClickListener { controller.confirmPairing() }
        confirmCancelButton.setOnClickListener { controller.cancelPairing() }
        observeCancelButton.setOnClickListener { controller.cancelPairing() }
    }

    override fun onStart() {
        super.onStart()
        controller.addListener(this)
        render()
    }

    override fun onStop() {
        controller.removeListener(this)
        super.onStop()
    }

    override fun onDestroy() {
        if (isFinishing) {
            when (controller.pairingSnapshot().state) {
                is PairingState.Observing, is PairingState.AwaitingConfirmation ->
                    controller.cancelPairing()
                else -> Unit
            }
        }
        super.onDestroy()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        if (this::hostInput.isInitialized) {
            outState.putString(KEY_HOST, hostInput.text.toString())
            outState.putString(KEY_PORT, portInput.text.toString())
            outState.putString(KEY_NAME, deviceNameInput.text.toString())
        }
        // Never save codeInput or any pairing secret in instance state.
    }

    override fun onPairingChanged() {
        render()
    }

    @Deprecated("Deprecated in Java")
    @Suppress("DEPRECATION")
    override fun onBackPressed() {
        when (controller.pairingSnapshot().state) {
            is PairingState.Observing, is PairingState.AwaitingConfirmation -> {
                controller.cancelPairing()
                super.onBackPressed()
            }
            is PairingState.Pairing -> {
                Toast.makeText(this, R.string.pairing_in_progress, Toast.LENGTH_SHORT).show()
            }
            else -> super.onBackPressed()
        }
    }

    private fun submitObservation() {
        localError = null
        val address = when (
            val parsed = ServerAddressParser.parse(
                hostInput.text.toString(),
                portInput.text.toString(),
            )
        ) {
            is AddressValidation.Valid -> parsed.address
            is AddressValidation.Invalid -> {
                localError = parsed.message
                render()
                return
            }
        }
        val error = controller.startPairingObservation(
            address,
            codeInput.text.toString(),
            deviceNameInput.text.toString(),
        )
        if (error == null) {
            codeInput.setText("")
        }
    }

    private fun render() {
        if (isFinishing) return
        val snapshot = controller.pairingSnapshot()
        val state = snapshot.state
        if (state is PairingState.Paired) {
            val intent = Intent(this, MainActivity::class.java).addFlags(
                Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP,
            )
            startActivity(intent)
            finish()
            return
        }

        val idle = state is PairingState.Idle
        formContainer.visibility = if (idle) View.VISIBLE else View.GONE
        progressContainer.visibility =
            if (state is PairingState.Observing || state is PairingState.Pairing) View.VISIBLE else View.GONE
        confirmContainer.visibility = if (state is PairingState.AwaitingConfirmation) View.VISIBLE else View.GONE

        val errorMessage = localError ?: snapshot.error
        if (idle && !errorMessage.isNullOrBlank()) {
            pairingError.visibility = View.VISIBLE
            pairingError.text = errorMessage
        } else {
            pairingError.visibility = View.GONE
        }

        when (state) {
            is PairingState.Observing -> {
                progressText.setText(R.string.pairing_observing)
                observeCancelButton.visibility = View.VISIBLE
            }
            is PairingState.Pairing -> {
                progressText.setText(R.string.pairing_sending)
                observeCancelButton.visibility = View.GONE
            }
            is PairingState.AwaitingConfirmation -> {
                fingerprintText.text = state.fingerprint
                confirmAddress.text = getString(R.string.pairing_confirm_address, state.address.baseUrl)
                codeInput.setText("")
            }
            else -> Unit
        }
    }

    companion object {
        private const val KEY_HOST = "pairing_host"
        private const val KEY_PORT = "pairing_port"
        private const val KEY_NAME = "pairing_device_name"
    }
}

package com.deckhand.app.platform

import android.annotation.SuppressLint
import com.deckhand.app.core.DeckhandTransport
import com.deckhand.app.core.Fingerprint
import com.deckhand.app.core.NetworkFailureKind
import com.deckhand.app.core.ObserveResult
import com.deckhand.app.core.ServerAddress
import com.deckhand.app.core.TransportRequest
import com.deckhand.app.core.TransportResult
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.ConnectException
import java.net.InetSocketAddress
import java.net.NoRouteToHostException
import java.net.ProtocolException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.Locale
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

/**
 * HTTPS/1.1 transport built directly on SSLSocket.
 *
 * Observation only reads the leaf certificate and closes the socket without writing HTTP bytes.
 * Requests pin the leaf SHA-256 fingerprint in a custom trust manager before any headers or token
 * are written. The transport never follows redirects, never retries, never uses a proxy and never
 * logs request or response data.
 */
class SocketTlsTransport : DeckhandTransport {
    override fun observeCertificate(address: ServerAddress, timeoutMs: Int): ObserveResult {
        return try {
            val context = SSLContext.getInstance("TLS")
            context.init(null, arrayOf<TrustManager>(ObserveOnlyTrustManager()), null)
            (context.socketFactory.createSocket() as SSLSocket).use { socket ->
                socket.connect(InetSocketAddress(address.host, address.port), timeoutMs)
                socket.soTimeout = timeoutMs
                socket.startHandshake()
                val certificate = socket.session.peerCertificates.firstOrNull() as? X509Certificate
                    ?: return ObserveResult.Failure(NetworkFailureKind.TLS_ERROR)
                ObserveResult.Certificate(Fingerprint.sha256(certificate.encoded))
            }
        } catch (error: Exception) {
            ObserveResult.Failure(classify(error))
        }
    }

    override fun request(
        address: ServerAddress,
        pinnedFingerprint: String,
        request: TransportRequest,
        timeoutMs: Int,
    ): TransportResult {
        val expectedPin = Fingerprint.normalize(pinnedFingerprint)
            ?: return TransportResult.Failure(NetworkFailureKind.PIN_MISMATCH)
        return try {
            val context = SSLContext.getInstance("TLS")
            context.init(null, arrayOf<TrustManager>(PinnedTrustManager(expectedPin)), null)
            (context.socketFactory.createSocket() as SSLSocket).use { socket ->
                socket.connect(InetSocketAddress(address.host, address.port), timeoutMs)
                socket.soTimeout = timeoutMs
                socket.startHandshake()

                // Defensive second check before any HTTP bytes are written.
                val leaf = socket.session.peerCertificates.firstOrNull() as? X509Certificate
                    ?: throw PinMismatchException()
                if (!Fingerprint.matches(expectedPin, Fingerprint.sha256(leaf.encoded))) {
                    throw PinMismatchException()
                }

                writeRequest(socket, address, request)
                readResponse(socket)
            }
        } catch (error: Exception) {
            TransportResult.Failure(classify(error))
        }
    }

    private fun writeRequest(socket: SSLSocket, address: ServerAddress, request: TransportRequest) {
        val bodyBytes = request.body?.toByteArray(Charsets.UTF_8)
        val headers = StringBuilder()
        headers.append(request.method).append(' ').append(request.path).append(" HTTP/1.1\r\n")
        headers.append("Host: ").append(address.hostHeader).append(':').append(address.port).append("\r\n")
        headers.append("Accept: application/json\r\n")
        headers.append("User-Agent: Deckhand-Android\r\n")
        headers.append("Connection: close\r\n")
        if (request.bearerToken != null) {
            headers.append("Authorization: Bearer ").append(request.bearerToken).append("\r\n")
        }
        if (bodyBytes != null) {
            headers.append("Content-Type: application/json; charset=utf-8\r\n")
            headers.append("Content-Length: ").append(bodyBytes.size).append("\r\n")
        }
        headers.append("\r\n")

        val output = socket.outputStream
        output.write(headers.toString().toByteArray(Charsets.UTF_8))
        if (bodyBytes != null) {
            output.write(bodyBytes)
        }
        output.flush()
    }

    private fun readResponse(socket: SSLSocket): TransportResult.HttpResponse {
        val input = BufferedInputStream(socket.inputStream)
        val statusLine = readLine(input) ?: throw ProtocolException("Missing HTTP status line")
        val statusParts = statusLine.split(' ', limit = 3)
        if (statusParts.size < 2 || !statusParts[0].startsWith("HTTP/")) {
            throw ProtocolException("Invalid HTTP status line")
        }
        val statusCode = statusParts[1].toIntOrNull() ?: throw ProtocolException("Invalid HTTP status code")
        if (statusCode !in 100..599) throw ProtocolException("HTTP status code out of range")

        val headers = HashMap<String, String>()
        while (true) {
            val line = readLine(input) ?: throw ProtocolException("Truncated HTTP headers")
            if (line.isEmpty()) break
            val colon = line.indexOf(':')
            if (colon > 0) {
                headers[line.substring(0, colon).trim().lowercase(Locale.ROOT)] =
                    line.substring(colon + 1).trim()
            }
        }

        val retryAfterHeader = headers["retry-after"]?.toIntOrNull()?.takeIf { it >= 0 }
        val transferEncoding = headers["transfer-encoding"]?.lowercase(Locale.ROOT).orEmpty()
        val bodyBytes = if (transferEncoding.contains("chunked")) {
            readChunkedBody(input)
        } else {
            val contentLengthText = headers["content-length"]
            if (contentLengthText != null) {
                val contentLength = contentLengthText.toIntOrNull()
                    ?: throw ProtocolException("Invalid Content-Length")
                if (contentLength !in 0..MAX_RESPONSE_BYTES) {
                    throw ProtocolException("Response too large")
                }
                val output = ByteArrayOutputStream(contentLength)
                readExact(input, contentLength, output)
                output.toByteArray()
            } else {
                readUntilEof(input)
            }
        }

        return TransportResult.HttpResponse(
            statusCode = statusCode,
            body = String(bodyBytes, Charsets.UTF_8),
            retryAfterHeaderSeconds = retryAfterHeader,
        )
    }

    private fun readChunkedBody(input: InputStream): ByteArray {
        val output = ByteArrayOutputStream()
        while (true) {
            val sizeLine = readLine(input) ?: throw ProtocolException("Missing chunk size")
            val sizeText = sizeLine.substringBefore(';').trim()
            val size = sizeText.toIntOrNull(16) ?: throw ProtocolException("Invalid chunk size")
            if (size < 0) throw ProtocolException("Invalid chunk size")
            if (size == 0) {
                while (true) {
                    val trailer = readLine(input) ?: break
                    if (trailer.isEmpty()) break
                }
                break
            }
            if (output.size() + size > MAX_RESPONSE_BYTES) {
                throw ProtocolException("Response too large")
            }
            readExact(input, size, output)
            val terminator = readLine(input)
            if (terminator == null || terminator.isNotEmpty()) {
                throw ProtocolException("Invalid chunk terminator")
            }
        }
        return output.toByteArray()
    }

    private fun readExact(input: InputStream, length: Int, output: ByteArrayOutputStream) {
        var remaining = length
        val buffer = ByteArray(4096)
        while (remaining > 0) {
            val read = input.read(buffer, 0, minOf(buffer.size, remaining))
            if (read <= 0) throw ProtocolException("Unexpected end of response")
            output.write(buffer, 0, read)
            remaining -= read
        }
    }

    private fun readUntilEof(input: InputStream): ByteArray {
        val output = ByteArrayOutputStream()
        val buffer = ByteArray(4096)
        while (true) {
            val read = input.read(buffer)
            if (read == -1) break
            if (output.size() + read > MAX_RESPONSE_BYTES) {
                throw ProtocolException("Response too large")
            }
            output.write(buffer, 0, read)
        }
        return output.toByteArray()
    }

    private fun readLine(input: InputStream): String? {
        val output = ByteArrayOutputStream()
        while (true) {
            val byte = input.read()
            if (byte == -1) {
                if (output.size() == 0) return null
                throw ProtocolException("Truncated line")
            }
            if (byte == '\n'.code) break
            if (byte == '\r'.code) continue
            if (output.size() >= MAX_LINE_BYTES) throw ProtocolException("Line too long")
            output.write(byte)
        }
        return String(output.toByteArray(), Charsets.UTF_8)
    }

    private fun classify(error: Throwable): NetworkFailureKind {
        var sawPinMismatch = false
        var sawUnknownHost = false
        var sawNoRoute = false
        var sawTimeout = false
        var sawConnect = false
        var sawProtocol = false
        var sawTls = false
        var current: Throwable? = error
        var depth = 0
        while (current != null && depth < 16) {
            when (current) {
                is PinMismatchException -> sawPinMismatch = true
                is UnknownHostException -> sawUnknownHost = true
                is NoRouteToHostException -> sawNoRoute = true
                is SocketTimeoutException -> sawTimeout = true
                is ConnectException -> sawConnect = true
                is ProtocolException -> sawProtocol = true
                is SSLException -> sawTls = true
            }
            val next = current.cause
            if (next === current) break
            current = next
            depth++
        }
        return when {
            sawPinMismatch -> NetworkFailureKind.PIN_MISMATCH
            sawUnknownHost -> NetworkFailureKind.UNKNOWN_HOST
            sawNoRoute -> NetworkFailureKind.NO_ROUTE
            sawTimeout -> NetworkFailureKind.TIMEOUT
            sawConnect -> NetworkFailureKind.CONNECTION_REFUSED
            sawProtocol -> NetworkFailureKind.INVALID_RESPONSE
            sawTls -> NetworkFailureKind.TLS_ERROR
            error is IOException -> NetworkFailureKind.NETWORK_ERROR
            else -> NetworkFailureKind.NETWORK_ERROR
        }
    }

    private class PinMismatchException : CertificateException("Certificate pin mismatch")

    /**
     * Both managers implement the framework interface but neither trusts the system CA store:
     * observe-only reads the leaf certificate before any HTTP bytes exist; pinned compares the
     * leaf SHA-256 against the confirmed fingerprint and rejects everything else.
     */
    @SuppressLint("CustomX509TrustManager")
    private class PinnedTrustManager(private val expectedFingerprint: String) : X509TrustManager {
        override fun checkServerTrusted(chain: Array<X509Certificate>?, authType: String?) {
            val leaf = chain?.firstOrNull() ?: throw CertificateException("No server certificate")
            val actual = Fingerprint.sha256(leaf.encoded)
            if (!Fingerprint.matches(expectedFingerprint, actual)) {
                throw PinMismatchException()
            }
        }

        override fun checkClientTrusted(chain: Array<X509Certificate>?, authType: String?) = Unit

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    /**
     * Used only by observeCertificate before any HTTP data is written. The observed fingerprint
     * must then be confirmed by the user and is pinned for the separate pairing request.
     */
    @SuppressLint("TrustAllX509TrustManager", "CustomX509TrustManager")
    private class ObserveOnlyTrustManager : X509TrustManager {
        override fun checkServerTrusted(chain: Array<X509Certificate>?, authType: String?) = Unit

        override fun checkClientTrusted(chain: Array<X509Certificate>?, authType: String?) = Unit

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    companion object {
        private const val MAX_LINE_BYTES = 8192
        private const val MAX_RESPONSE_BYTES = 128 * 1024
    }
}

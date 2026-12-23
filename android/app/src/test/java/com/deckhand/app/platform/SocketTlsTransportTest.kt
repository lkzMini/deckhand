package com.deckhand.app.platform

import com.deckhand.app.core.Fingerprint
import com.deckhand.app.core.NetworkFailureKind
import com.deckhand.app.core.ObserveResult
import com.deckhand.app.core.ServerAddress
import com.deckhand.app.core.TransportRequest
import com.deckhand.app.core.TransportResult
import java.io.BufferedReader
import java.io.File
import java.net.InetAddress
import java.security.KeyStore
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread
import org.junit.After
import org.junit.AfterClass
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.BeforeClass
import org.junit.Test

/** Runs the real transport against a local TLS server with a throwaway certificate. */
class SocketTlsTransportTest {
    private val server = TestServer()
    private val address = ServerAddress("127.0.0.1", server.port)
    private val get = TransportRequest("GET", "/state", null, "token-value-0123456789")
    private val post = TransportRequest("POST", "/act", null, "token-value-0123456789")

    @After
    fun stop() = server.close()

    @Test
    fun observingSendsNoHttpBytes() {
        val result = SocketTlsTransport().observeCertificate(address, TIMEOUT)
        assertEquals(ObserveResult.Certificate(pin), result)
        Thread.sleep(100)
        assertTrue(server.requests.isEmpty())
    }

    @Test
    fun wrongPinIsRefusedBeforeAnythingIsSent() {
        for (keepAlive in listOf(false, true)) {
            val result = SocketTlsTransport(keepAlive).request(address, "0".repeat(64), get, TIMEOUT)
            assertEquals(TransportResult.Failure(NetworkFailureKind.PIN_MISMATCH), result)
        }
        Thread.sleep(100)
        assertTrue(server.requests.isEmpty())
    }

    @Test
    fun defaultTransportOpensOneConnectionPerRequest() {
        val transport = SocketTlsTransport()
        repeat(2) { assertOk(transport.request(address, pin, get, TIMEOUT)) }
        assertEquals(2, server.connections.get())
    }

    @Test
    fun keepAliveReusesThePinnedConnection() {
        val transport = SocketTlsTransport(keepAlive = true)
        repeat(3) { assertOk(transport.request(address, pin, get, TIMEOUT)) }
        assertOk(transport.request(address, pin, post, TIMEOUT))
        assertEquals(1, server.connections.get())

        transport.disconnect()
        assertOk(transport.request(address, pin, get, TIMEOUT))
        assertEquals(2, server.connections.get())
    }

    @Test
    fun keptConnectionIsNotUsedForAnotherPin() {
        val transport = SocketTlsTransport(keepAlive = true)
        assertOk(transport.request(address, pin, get, TIMEOUT))
        val result = transport.request(address, "1".repeat(64), get, TIMEOUT)
        assertEquals(TransportResult.Failure(NetworkFailureKind.PIN_MISMATCH), result)
        assertEquals(1, server.requests.size)
    }

    @Test
    fun connectionClosedWhileIdleIsReplaced() {
        val transport = SocketTlsTransport(keepAlive = true)
        assertOk(transport.request(address, pin, post, TIMEOUT))
        server.dropConnections()
        Thread.sleep(100)
        assertOk(transport.request(address, pin, post, TIMEOUT))
        assertEquals(2, server.requests.size)
    }

    @Test
    fun onlyReadsAreRepeatedWhenAKeptConnectionDies() {
        val transport = SocketTlsTransport(keepAlive = true)
        assertOk(transport.request(address, pin, get, TIMEOUT))
        server.dropNextRequest = true
        assertOk(transport.request(address, pin, get, TIMEOUT))
        assertEquals(3, server.requests.size)

        server.dropNextRequest = true
        assertTrue(transport.request(address, pin, post, TIMEOUT) is TransportResult.Failure)
        assertEquals(1, server.requests.count { it.startsWith("POST") })
    }

    private fun assertOk(result: TransportResult) {
        assertEquals(TransportResult.HttpResponse(200, "{}"), result)
    }

    private class TestServer : AutoCloseable {
        val connections = AtomicInteger()
        val requests = CopyOnWriteArrayList<String>()

        @Volatile
        var dropNextRequest = false

        private val sockets = CopyOnWriteArrayList<SSLSocket>()
        private val listener = serverContext.serverSocketFactory
            .createServerSocket(0, 10, InetAddress.getByName("127.0.0.1")) as SSLServerSocket
        val port: Int = listener.localPort

        init {
            thread(isDaemon = true) {
                while (!listener.isClosed) {
                    val socket = try {
                        listener.accept() as SSLSocket
                    } catch (_: Exception) {
                        break
                    }
                    sockets.add(socket)
                    connections.incrementAndGet()
                    thread(isDaemon = true) { serve(socket) }
                }
            }
        }

        fun dropConnections() {
            sockets.forEach { it.close() }
            sockets.clear()
        }

        override fun close() {
            listener.close()
            dropConnections()
        }

        private fun serve(socket: SSLSocket) {
            try {
                val reader: BufferedReader = socket.inputStream.bufferedReader()
                while (true) {
                    val requestLine = reader.readLine() ?: return
                    while (!reader.readLine().isNullOrEmpty()) Unit
                    requests.add(requestLine)
                    if (dropNextRequest) {
                        dropNextRequest = false
                        socket.close()
                        return
                    }
                    socket.outputStream.write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}".toByteArray())
                    socket.outputStream.flush()
                }
            } catch (_: Exception) {
                // The client went away or refused the certificate.
            }
        }
    }

    companion object {
        private const val TIMEOUT = 3000
        private const val PASSWORD = "test-only"
        private lateinit var serverContext: SSLContext
        private lateinit var pin: String
        private lateinit var directory: File

        @BeforeClass
        @JvmStatic
        fun createCertificate() {
            directory = File.createTempFile("deckhand", "tls").apply {
                delete()
                mkdirs()
            }
            val store = File(directory, "test.p12")
            val keytool = File(System.getProperty("java.home"), "bin/keytool").path
            val exitCode = ProcessBuilder(
                keytool, "-genkeypair", "-alias", "test", "-keyalg", "RSA", "-keysize", "2048",
                "-dname", "CN=Deckhand Test", "-validity", "2", "-storetype", "PKCS12",
                "-keystore", store.path, "-storepass", PASSWORD,
            ).redirectErrorStream(true).start().waitFor()
            assertEquals(0, exitCode)

            val keyStore = KeyStore.getInstance("PKCS12")
            store.inputStream().use { keyStore.load(it, PASSWORD.toCharArray()) }
            pin = Fingerprint.sha256(keyStore.getCertificate("test").encoded)
            val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
            keys.init(keyStore, PASSWORD.toCharArray())
            serverContext = SSLContext.getInstance("TLS").apply { init(keys.keyManagers, null, null) }
        }

        @AfterClass
        @JvmStatic
        fun deleteCertificate() {
            directory.deleteRecursively()
        }
    }
}

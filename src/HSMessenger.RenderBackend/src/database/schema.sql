-- HS Messenger Render Backend Database Schema
-- PostgreSQL

-- Enable UUID extension
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

-- Devices table - stores registered devices
CREATE TABLE IF NOT EXISTS devices (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    fingerprint VARCHAR(64) UNIQUE NOT NULL,  -- SHA-256 hex
    display_name VARCHAR(255) NOT NULL,
    device_type VARCHAR(100),
    permanent_public_key BYTEA NOT NULL,  -- SPKI format
    is_temporary BOOLEAN DEFAULT FALSE,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    last_seen_at TIMESTAMPTZ DEFAULT NOW(),
    is_online BOOLEAN DEFAULT FALSE
);

CREATE INDEX idx_devices_fingerprint ON devices(fingerprint);
CREATE INDEX idx_devices_online ON devices(is_online);

-- Sessions table - active WebSocket connections
CREATE TABLE IF NOT EXISTS sessions (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    connection_id VARCHAR(64) NOT NULL,  -- WebSocket connection identifier
    transport_type VARCHAR(20) DEFAULT 'websocket',
    connected_at TIMESTAMPTZ DEFAULT NOW(),
    last_activity_at TIMESTAMPTZ DEFAULT NOW(),
    metadata JSONB DEFAULT '{}'
);

CREATE INDEX idx_sessions_device_id ON sessions(device_id);
CREATE INDEX idx_sessions_connection_id ON sessions(connection_id);

-- Messages table - encrypted message relay
CREATE TABLE IF NOT EXISTS messages (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    sender_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    recipient_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    message_id VARCHAR(64) NOT NULL,  -- Client-generated message ID
    message_type VARCHAR(50) NOT NULL,  -- text, file, voice, etc.
    encrypted_payload BYTEA NOT NULL,  -- Encrypted message content
    payload_nonce BYTEA NOT NULL,  -- AES-GCM nonce
    payload_tag BYTEA NOT NULL,  -- AES-GCM auth tag
    associated_data BYTEA,  -- Optional associated data for AEAD
    status VARCHAR(20) DEFAULT 'pending',  -- pending, delivered, read, failed
    sent_at TIMESTAMPTZ DEFAULT NOW(),
    delivered_at TIMESTAMPTZ,
    read_at TIMESTAMPTZ,
    expires_at TIMESTAMPTZ  -- For automatic cleanup
);

CREATE INDEX idx_messages_sender_id ON messages(sender_id);
CREATE INDEX idx_messages_recipient_id ON messages(recipient_id);
CREATE INDEX idx_messages_status ON messages(status);
CREATE INDEX idx_messages_sent_at ON messages(sent_at);
CREATE INDEX idx_messages_expires_at ON messages(expires_at);

-- File transfers table
CREATE TABLE IF NOT EXISTS file_transfers (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    sender_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    recipient_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    transfer_id VARCHAR(64) NOT NULL,  -- Client-generated transfer ID
    file_name VARCHAR(512) NOT NULL,
    file_size BIGINT NOT NULL,
    mime_type VARCHAR(255),
    file_hash VARCHAR(64),  -- SHA-256 hex
    encryption_key BYTEA NOT NULL,  -- Encrypted file key
    key_nonce BYTEA NOT NULL,
    key_tag BYTEA NOT NULL,
    status VARCHAR(20) DEFAULT 'pending',  -- pending, in_progress, completed, failed
    chunks_total INTEGER DEFAULT 0,
    chunks_received INTEGER DEFAULT 0,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    expires_at TIMESTAMPTZ
);

CREATE INDEX idx_file_transfers_sender_id ON file_transfers(sender_id);
CREATE INDEX idx_file_transfers_recipient_id ON file_transfers(recipient_id);
CREATE INDEX idx_file_transfers_status ON file_transfers(status);

-- File chunks table
CREATE TABLE IF NOT EXISTS file_chunks (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    transfer_id UUID NOT NULL REFERENCES file_transfers(id) ON DELETE CASCADE,
    chunk_index INTEGER NOT NULL,
    chunk_data BYTEA NOT NULL,
    chunk_nonce BYTEA NOT NULL,
    chunk_tag BYTEA NOT NULL,
    received_at TIMESTAMPTZ DEFAULT NOW(),
    UNIQUE(transfer_id, chunk_index)
);

CREATE INDEX idx_file_chunks_transfer_id ON file_chunks(transfer_id);

-- Voice messages table
CREATE TABLE IF NOT EXISTS voice_messages (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    sender_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    recipient_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    message_id VARCHAR(64) NOT NULL,
    duration_ms INTEGER NOT NULL,
    file_size BIGINT NOT NULL,
    audio_format VARCHAR(50) DEFAULT 'opus',
    encryption_key BYTEA NOT NULL,
    key_nonce BYTEA NOT NULL,
    key_tag BYTEA NOT NULL,
    status VARCHAR(20) DEFAULT 'pending',
    chunks_total INTEGER DEFAULT 0,
    chunks_received INTEGER DEFAULT 0,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    expires_at TIMESTAMPTZ
);

CREATE INDEX idx_voice_messages_sender_id ON voice_messages(sender_id);
CREATE INDEX idx_voice_messages_recipient_id ON voice_messages(recipient_id);

-- Voice chunks table
CREATE TABLE IF NOT EXISTS voice_chunks (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    voice_message_id UUID NOT NULL REFERENCES voice_messages(id) ON DELETE CASCADE,
    chunk_index INTEGER NOT NULL,
    chunk_data BYTEA NOT NULL,
    chunk_nonce BYTEA NOT NULL,
    chunk_tag BYTEA NOT NULL,
    received_at TIMESTAMPTZ DEFAULT NOW(),
    UNIQUE(voice_message_id, chunk_index)
);

CREATE INDEX idx_voice_chunks_voice_message_id ON voice_chunks(voice_message_id);

-- Device trust relationships
CREATE TABLE IF NOT EXISTS device_trust (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    trusted_device_fingerprint VARCHAR(64) NOT NULL,
    trusted_device_name VARCHAR(255),
    trusted_at TIMESTAMPTZ DEFAULT NOW(),
    trust_level VARCHAR(20) DEFAULT 'full',  -- full, limited, pending
    UNIQUE(device_id, trusted_device_fingerprint)
);

CREATE INDEX idx_device_trust_device_id ON device_trust(device_id);

-- Offline message queue (for devices not connected)
CREATE TABLE IF NOT EXISTS offline_queue (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    recipient_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    message_id UUID NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
    queued_at TIMESTAMPTZ DEFAULT NOW(),
    attempts INTEGER DEFAULT 0,
    last_attempt_at TIMESTAMPTZ,
    UNIQUE(recipient_id, message_id)
);

CREATE INDEX idx_offline_queue_recipient_id ON offline_queue(recipient_id);

-- Rate limiting
CREATE TABLE IF NOT EXISTS rate_limits (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    identifier VARCHAR(255) NOT NULL,  -- IP or device fingerprint
    window_start TIMESTAMPTZ NOT NULL,
    request_count INTEGER DEFAULT 1,
    UNIQUE(identifier, window_start)
);

CREATE INDEX idx_rate_limits_identifier ON rate_limits(identifier);
CREATE INDEX idx_rate_limits_window ON rate_limits(window_start);

-- Audit log
CREATE TABLE IF NOT EXISTS audit_log (
    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    event_type VARCHAR(100) NOT NULL,
    device_id UUID REFERENCES devices(id) ON DELETE SET NULL,
    details JSONB DEFAULT '{}',
    ip_address INET,
    created_at TIMESTAMPTZ DEFAULT NOW()
);

CREATE INDEX idx_audit_log_device_id ON audit_log(device_id);
CREATE INDEX idx_audit_log_created_at ON audit_log(created_at);

-- Function to clean expired data
CREATE OR REPLACE FUNCTION clean_expired_data()
RETURNS void AS $$
BEGIN
    -- Clean expired messages
    DELETE FROM messages WHERE expires_at IS NOT NULL AND expires_at < NOW();

    -- Clean expired file transfers
    DELETE FROM file_transfers WHERE expires_at IS NOT NULL AND expires_at < NOW();

    -- Clean expired voice messages
    DELETE FROM voice_messages WHERE expires_at IS NOT NULL AND expires_at < NOW();

    -- Clean old rate limits (older than 1 hour)
    DELETE FROM rate_limits WHERE window_start < NOW() - INTERVAL '1 hour';

    -- Clean old audit logs (older than 30 days)
    DELETE FROM audit_log WHERE created_at < NOW() - INTERVAL '30 days';
END;
$$ LANGUAGE plpgsql;

-- Function to update device last_seen
CREATE OR REPLACE FUNCTION update_device_last_seen(p_fingerprint VARCHAR)
RETURNS void AS $$
BEGIN
    UPDATE devices
    SET last_seen_at = NOW(), is_online = TRUE
    WHERE fingerprint = p_fingerprint;
END;
$$ LANGUAGE plpgsql;

-- Function to mark device offline
CREATE OR REPLACE FUNCTION mark_device_offline(p_fingerprint VARCHAR)
RETURNS void AS $$
BEGIN
    UPDATE devices
    SET is_online = FALSE
    WHERE fingerprint = p_fingerprint;
END;
$$ LANGUAGE plpgsql;
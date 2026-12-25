// Independent v1 phone for the desktop test runner. The WebSocket destination
// is always 127.0.0.1. This process trusts the temporary test certificate via
// NODE_EXTRA_CA_CERTS. No machine or user certificate store is modified.
'use strict'
const assert = require('node:assert/strict')
const { createHash, generateKeyPairSync, randomBytes, sign } = require('node:crypto')
const tls = require('node:tls')
const { once } = require('node:events')

const random = size => randomBytes(size).toString('base64url')
const hash = data => createHash('sha256').update(data).digest('hex').toUpperCase()
const timer = setTimeout(() => process.exit(2), 22000)
let phase = 'offer'

async function main() {
  let input = ''
  for await (const chunk of process.stdin) input += chunk
  const { port, link } = JSON.parse(input)
  assert.ok(Number.isInteger(port) && port > 0 && port <= 65535)
  const match = /^qinghe:\/\/pair\?code=([A-Za-z0-9_-]+)$/.exec(link)
  assert.ok(match && link.length <= 2048)
  const raw = Buffer.from(match[1], 'base64url')
  const offer = JSON.parse(raw.toString('utf8'))
  assert.equal(Buffer.from(JSON.stringify(offer)).toString('base64url'), match[1])
  assert.deepEqual(Object.keys(offer), ['v', 'aud', 'inviteId', 'expiresAt', 'label', 'hostPin', 'direct', 'relay'])
  assert.equal(offer.v, 1)
  assert.equal(offer.aud, 'qinghe.mobile')
  assert.equal(offer.label, '青禾的电脑')
  assert.equal(offer.direct, 'wss://192.168.23.12:48631')
  assert.equal(offer.relay, false)
  assert.ok(offer.expiresAt > Date.now() && offer.expiresAt <= Date.now() + 120000)
  assert.equal(Buffer.from(offer.inviteId, 'base64url').length, 16)

  phase = 'certificate'
  const probe = tls.connect({ host: '127.0.0.1', port, rejectUnauthorized: true })
  try {
    await once(probe, 'secureConnect')
    const certificate = probe.getPeerX509Certificate()
    assert.equal(certificate.checkIP('127.0.0.1'), '127.0.0.1')
    assert.equal(hash(certificate.publicKey.export({type: 'spki', format: 'der'})), offer.hostPin)
    assert.ok(Date.parse(certificate.validFrom) <= Date.now() && Date.now() < Date.parse(certificate.validTo))
  } finally { probe.end() }

  const { publicKey: pub, privateKey } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' })
  const publicKey = pub.export({ format: 'der', type: 'spki' }).toString('base64url')
  const request = random(16)
  const scope = 'ledger.read'
  const nonces = new Set()
  async function connect(mode, deviceId = '') {
    phase = mode + ' connect'
    const ws = new WebSocket('wss://127.0.0.1:' + port + '/qinghe/v1')
    const messages = []
    let waiting, failure
    ws.onmessage = event => {
      if (waiting) { waiting.resolve(event.data); waiting = null }
      else messages.push(event.data)
    }
    ws.onclose = ws.onerror = () => {
      failure = new Error('closed')
      if (waiting) { waiting.reject(failure); waiting = null }
    }
    await once(ws, 'open')
    function send(message) { ws.send(JSON.stringify(message)) }
    async function receive(op) {
      phase = mode + ' ' + op
      if (!messages.length && failure) throw failure
      const data = messages.length ? messages.shift() :
        await new Promise((resolve, reject) => { waiting = { resolve, reject } })
      assert.equal(typeof data, 'string')
      assert.ok(data.length <= 4096)
      const json = JSON.parse(data)
      assert.equal(json.op, op)
      return json
    }

    const client = random(32)
    send({ op: 'hello', v: 1, mode, client, scope })
    const challenge = await receive('challenge')
    assert.equal(challenge.client, client)
    assert.equal(challenge.v, 1)
    assert.equal(challenge.scope, scope)
    const nonce = challenge.nonce
    assert.equal(Buffer.from(nonce, 'base64url').length, 32)
    assert.ok(!nonces.has(nonce))
    nonces.add(nonce)
    const requestId = mode === 'session' ? '' : request
    const inviteId = mode === 'pair' ? offer.inviteId : ''
    const bytes = ['qinghe-ledger-v1', mode, offer.hostPin, client, nonce, requestId,
      inviteId, deviceId, scope, publicKey].join('\n')
    const signature = sign('sha256', Buffer.from(bytes, 'utf8'),
      { key: privateKey, dsaEncoding: 'der' }).toString('base64url')
    send({ op: 'proof', mode, scope, client, nonce, requestId, inviteId, deviceId, publicKey, signature })
    return { send, receive, close: () => ws.close() }
  }

  const pair = await connect('pair')
  assert.equal((await pair.receive('pending')).requestId, request)
  process.stdout.write(hash(request + '\n' + publicKey).slice(0, 8) + '\n')
  const approval = await pair.receive('approved')
  assert.equal(approval.requestId, request)
  assert.equal(approval.scope, scope)
  assert.match(approval.deviceId, /^[A-Za-z0-9_-]{1,96}$/)
  pair.close()
  const query = await connect('query')
  assert.equal((await query.receive('approved')).deviceId, approval.deviceId)
  query.close()
  const session = await connect('session', approval.deviceId)
  const authenticated = await session.receive('authenticated')
  assert.equal(authenticated.scope, scope)
  assert.equal(authenticated.deviceId, approval.deviceId)
  session.send({op: 'ping', id: 'from-node'})
  assert.equal((await session.receive('pong')).id, 'from-node')
  const revision = 'phone-1'
  session.send({op: 'ready', revision})
  const day = '2026-12-25'
  const overall = {income: 0, expense: 1234, n: 1}
  const seen = new Set()
  for (let i = 0; i < 3; i++) {
    const { method, params, id, revision: rev } = await session.receive('read')
    assert.match(id, /^[A-Za-z0-9_-]{1,64}$/)
    assert.equal(rev, revision)
    assert.ok(!seen.has(id))
    seen.add(id)
    let data
    if (i === 0) {
      assert.equal(method, 'ledger.meta')
      assert.deepEqual(params, {})
      data = {count: 1, range: {start: day, end: day},
        categories: [{id: 1, kind: 'expense', name: '通勤', emoji: '🚲', historical: false}],
        tags: [{id: 't', name: '日常', emoji: ''}]}
    } else {
      assert.equal(params.start, '2026-12-01')
      assert.equal(params.end, '2026-12-31')
      if (method === 'ledger.bills') {
        assert.equal(params.offset, 0)
        data = {rows: [{id: 'a', kind: 'expense', cents: 1234, day, category: 1, tags: ['t'],
          note: '中文备注 · 地铁', photoCount: 2, created_at: 1798200000000, updated_at: 1798200000000}], next: -1}
      } else {
        assert.equal(method, 'ledger.stats')
        data = {overall, categories: [{id: 1, ...overall}], tags: [{id: 't', ...overall}],
          daily: [{day, expenseCount: 1, ...overall}]}
      }
    }
    session.send({op: 'result', id, revision, data})
  }
  await session.receive('revoked')
  session.close()
}

main().then(() => { clearTimeout(timer); process.exitCode = 0 }).catch(() => {
  // Restrict failure output to named test phases. Never log a proof or QR payload.
  process.stderr.write('Node phone failed during ' + phase + '\n')
  process.exit(1)
})

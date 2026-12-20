// k6 load test of the AI Assistant: 10 bakers use the chat screen at the same time.
//
//   k6 run -e EMAIL=... -e PASSWORD=... tests/load/assistant.js              (no model calls, costs nothing)
//   k6 run -e EMAIL=... -e PASSWORD=... -e CHAT=1 tests/load/assistant.js    (each baker also sends one real message)
//
// Local addresses are the defaults; for a deployed stack pass -e CORE_URL=https://host/core -e ASSISTANT_URL=https://host/assistant.
//
// Every iteration opens the chat as the client does: the conversation list, the messages of a conversation and
// today's usage. With CHAT=1 each virtual user sends exactly one message, 10 in total: that fits the limit of
// 10 messages per minute of one account and costs about 0.01 USD on the main model.
// Thresholds: p95 below 1 s for the service's own endpoints, below 20 s for an answer of the model, under 1 % errors.
import http from 'k6/http';
import exec from 'k6/execution';
import { check, sleep } from 'k6';

const CORE = `${__ENV.CORE_URL || 'http://localhost:5080'}/api/v1`;
const ASSISTANT = `${__ENV.ASSISTANT_URL || 'http://localhost:5081'}/api/v1`;
const CHAT = __ENV.CHAT === '1';
const BAKERS = 10;

const QUESTIONS = [
  'Which recipes do I have?',
  'When should I feed my starter?',
  'What data is missing in my workspace?',
  'Какие у меня есть рецепты?',
  'Каких цен не хватает для расчёта стоимости?',
];

export const options = {
  scenarios: {
    bakers: { executor: 'constant-vus', vus: BAKERS, duration: '1m' },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{name:conversations}': ['p(95)<1000'],
    'http_req_duration{name:messages}': ['p(95)<1000'],
    'http_req_duration{name:usage}': ['p(95)<1000'],
    'http_req_duration{name:chat}': ['p(95)<20000'],
  },
};

// The auth endpoints are rate limited per IP, so setup signs in once and every virtual user reuses the token.
export function setup() {
  if (!__ENV.EMAIL || !__ENV.PASSWORD) {
    throw new Error('Pass -e EMAIL=... -e PASSWORD=... of an existing account.');
  }

  const json = { headers: { 'Content-Type': 'application/json' } };
  const login = http.post(`${CORE}/auth/login`, JSON.stringify({ email: __ENV.EMAIL, password: __ENV.PASSWORD }), json);
  if (login.status !== 200) {
    throw new Error(`Login failed with ${login.status}.`);
  }

  const headers = { Authorization: `Bearer ${login.json('accessToken')}`, 'Content-Type': 'application/json' };
  const conversationIds = [];
  for (let i = 0; i < BAKERS; i++) {
    const created = http.post(`${ASSISTANT}/conversations`, JSON.stringify({ title: `k6 load ${i + 1}` }), { headers });
    if (created.status !== 201 && created.status !== 200) {
      throw new Error(`Conversation was not created: ${created.status}.`);
    }
    conversationIds.push(created.json('id'));
  }

  return { headers, conversationIds };
}

export default function (data) {
  const conversationId = data.conversationIds[(exec.vu.idInTest - 1) % BAKERS];
  const params = (name, timeout) => ({ headers: data.headers, tags: { name }, timeout: timeout || '10s' });

  check(http.get(`${ASSISTANT}/conversations`, params('conversations')), { 'conversations 200': (r) => r.status === 200 });
  check(http.get(`${ASSISTANT}/conversations/${conversationId}/messages`, params('messages')), {
    'messages 200': (r) => r.status === 200,
  });
  check(http.get(`${ASSISTANT}/usage/me`, params('usage')), { 'usage 200': (r) => r.status === 200 });

  if (CHAT && exec.vu.iterationInScenario === 0) {
    const content = QUESTIONS[(exec.vu.idInTest - 1) % QUESTIONS.length];
    const reply = http.post(`${ASSISTANT}/conversations/${conversationId}/messages`, JSON.stringify({ content }), params('chat', '90s'));
    check(reply, {
      'chat 200': (r) => r.status === 200,
      'chat has an answer': (r) => r.status === 200 && r.json('message.content').length > 0,
    });
  }

  sleep(1);
}

export function teardown(data) {
  for (const id of data.conversationIds) {
    http.del(`${ASSISTANT}/conversations/${id}`, null, { headers: data.headers });
  }
}


import http from 'k6/http';
import { check } from 'k6';
import { Trend, Counter, Rate } from 'k6/metrics';

// ============================================
// CONFIGURATION
// ============================================

const BASE_URL = __ENV.BASE_URL || 'https://localhost:7086';

const SEND_OTP_URL = `${BASE_URL}/api/v1/auth/send`;
const VERIFY_OTP_URL = `${BASE_URL}/api/v1/auth/verify`;
const CREATE_POLL_URL = `${BASE_URL}/api/v1/polls`;

const TEST_OTP = __ENV.TEST_OTP || '123456';

const USER_COUNT = Number(__ENV.USER_COUNT || 50);
const PHONE_PREFIX = '+919999900';

// ============================================
// CUSTOM METRICS
// ============================================

const sendOtpDuration = new Trend('send_otp_duration');
const verifyOtpDuration = new Trend('verify_otp_duration');
const createPollDuration = new Trend('create_poll_duration');
const workflowDuration = new Trend('complete_workflow_duration');

const workflowSuccess = new Rate('workflow_success');
const workflowFailures = new Counter('workflow_failures');

// ============================================
// TEST CONFIGURATION
// ============================================

export const options = {
    insecureSkipTLSVerify: true,

    scenarios: {
        authentication_and_poll_creation: {
            executor: 'per-vu-iterations',
            vus: USER_COUNT,
            iterations: 1,
            maxDuration: '3m',
        },
    },

    thresholds: {
        http_req_failed: ['rate<0.01'],
        checks: ['rate>0.99'],

        'http_req_duration{endpoint:send_otp}': [
            'p(95)<500',
        ],

        'http_req_duration{endpoint:verify_otp}': [
            'p(95)<500',
        ],

        'http_req_duration{endpoint:create_poll}': [
            'p(95)<500',
        ],

        send_otp_duration: ['p(95)<500'],
        verify_otp_duration: ['p(95)<500'],
        create_poll_duration: ['p(95)<500'],
        complete_workflow_duration: ['p(95)<2000'],

        workflow_success: ['rate>0.99'],
    },
};

// ============================================
// JWT EXTRACTION
// ============================================

// Supports common response shapes:
// { accessToken: "..." }
// { token: "..." }
// { data: { accessToken: "..." } }
// { data: { token: "..." } }

function extractJwt(responseBody) {
    const preferredKeys = [
        'accessToken',
        'access_token',
        'token',
        'jwt',
    ];

    function search(value) {
        if (!value || typeof value !== 'object') {
            return null;
        }

        for (const key of preferredKeys) {
            const candidate = value[key];

            if (
                typeof candidate === 'string' &&
                candidate.trim().length > 0
            ) {
                return candidate.trim();
            }
        }

        for (const key in value) {
            const result = search(value[key]);

            if (result) {
                return result;
            }
        }

        return null;
    }

    return search(responseBody);
}

// ============================================
// POLL PAYLOAD GENERATOR
// ============================================

function generatePollPayload(userIndex) {
    const uniqueId = `${userIndex}-${Date.now()}`;

    const expiresAt = new Date(
        Date.now() + 24 * 60 * 60 * 1000
    ).toISOString();

    return {
        question: `K6 Load Test Poll ${uniqueId}`,
        contentType: 'question',
        expiresAt,

        options: [
            {
                text: 'Option A',
                displayOrder: 1,
            },
            {
                text: 'Option B',
                displayOrder: 2,
            },
            {
                text: 'Option C',
                displayOrder: 3,
            },
        ],

        mediaUploadSessionId: null,
    };
}

// ============================================
// COMPLETE USER WORKFLOW
// ============================================

export default function () {
    const workflowStart = Date.now();

    const userIndex = __VU;

    const phoneNumber =
        `${PHONE_PREFIX}${String(userIndex).padStart(3, '0')}`;

    const installationId = `k6-device-${userIndex}`;

    const headers = {
        'Content-Type': 'application/json',
        Accept: 'application/json',
    };

    let success = false;

    try {
        // ========================================
        // STEP 1: SEND OTP
        // ========================================

        const sendResponse = http.post(
            SEND_OTP_URL,
            JSON.stringify({
                phoneNumber: phoneNumber,
            }),
            {
                headers,
                tags: {
                    endpoint: 'send_otp',
                },
            }
        );

        sendOtpDuration.add(sendResponse.timings.duration);

        const sendSuccess = check(sendResponse, {
            'send OTP: accepted': (r) =>
                r.status === 200 || r.status === 202,
        });

        if (!sendSuccess) {
            console.error(
                `SEND OTP FAILED | User=${userIndex} | Status=${sendResponse.status}`
            );

            return;
        }

        // ========================================
        // STEP 2: VERIFY OTP
        // ========================================

        const verifyResponse = http.post(
            VERIFY_OTP_URL,
            JSON.stringify({
                phoneNumber: phoneNumber,
                otp: TEST_OTP,
                device: {
                    installationId: installationId,
                    platform: 'Android',
                },
            }),
            {
                headers,
                tags: {
                    endpoint: 'verify_otp',
                },
            }
        );

        verifyOtpDuration.add(verifyResponse.timings.duration);

        const verifySuccess = check(verifyResponse, {
            'verify OTP: successful': (r) =>
                r.status === 200,
        });

        if (!verifySuccess) {
            console.error(
                `VERIFY OTP FAILED | User=${userIndex} | Status=${verifyResponse.status}`
            );

            return;
        }

        // ========================================
        // STEP 3: EXTRACT JWT
        // ========================================

        let responseBody;

        try {
            responseBody = verifyResponse.json();
        } catch (_) {
            console.error(
                `JWT EXTRACTION FAILED | User=${userIndex} | Invalid JSON response`
            );

            return;
        }

        const jwtToken = extractJwt(responseBody);

        const jwtSuccess = check(jwtToken, {
            'verify response: JWT exists': (token) =>
                typeof token === 'string' && token.length > 0,
        });

        if (!jwtSuccess) {
            console.error(
                `JWT EXTRACTION FAILED | User=${userIndex} | No supported token field found`
            );

            return;
        }

        // ========================================
        // STEP 4: CREATE POLL
        // ========================================

        const pollHeaders = {
            'Content-Type': 'application/json',
            Accept: 'application/json',
            Authorization: jwtToken.startsWith('Bearer ')
                ? jwtToken
                : `Bearer ${jwtToken}`,
        };

        const pollResponse = http.post(
            CREATE_POLL_URL,
            JSON.stringify(generatePollPayload(userIndex)),
            {
                headers: pollHeaders,
                tags: {
                    endpoint: 'create_poll',
                },
            }
        );

        createPollDuration.add(pollResponse.timings.duration);

        const pollSuccess = check(pollResponse, {
            'poll creation: successful': (r) =>
                r.status === 200 || r.status === 201,
        });
if (!pollSuccess) {
    console.error(
        `POLL CREATION FAILED | User=${userIndex}\n` +
        `Status: ${pollResponse.status}\n` +
        `Response: ${String(pollResponse.body).slice(0, 2000)}\n` +
        `TraceId: ${pollResponse.headers['Trace-Id'] || 'N/A'}`
    );

    return;
}
        success = true;

        console.log(
            `WORKFLOW SUCCESS | User=${userIndex} | PollStatus=${pollResponse.status}`
        );
    } finally {
        workflowDuration.add(Date.now() - workflowStart);

        workflowSuccess.add(success);

        if (!success) {
            workflowFailures.add(1);
        }
    }
}


import http from 'k6/http';
import { check } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';
import exec from 'k6/execution';

// --------------------------------------------------
// Configuration
// --------------------------------------------------

const BASE_URL = __ENV.BASE_URL || 'https://localhost:7086';

const SEND_OTP_URL = `${BASE_URL}/api/v1/auth/send`;
const VERIFY_OTP_URL = `${BASE_URL}/api/v1/auth/verify`;
const VOTE_URL = `${BASE_URL}/api/v1/vote`;

const TEST_OTP = __ENV.TEST_OTP || '123456';

// 1,000 distinct review accounts.
const USER_COUNT = 1000;

// Existing numbering convention:
// +919999900001 ... +919999900999, +919999901000
const PHONE_PREFIX = '+91999990';

// One card and one option.
const SHARE_CODE ='8b4ea99b9b';
const OPTION_ID ='46b13536-79d3-4cf7-9aea-70f22561be7a';

const CUSTOM_ANSWER = __ENV.CUSTOM_ANSWER || '';
const REASON = __ENV.REASON || '';

// Load target.
const TARGET_RATE = 100;
const TEST_DURATION = '10s';

// Authenticate in batches to avoid sending 1,000
// authentication requests in one enormous batch.
const AUTH_BATCH_SIZE = 50;

// --------------------------------------------------
// Metrics
// --------------------------------------------------

const successfulVotes = new Counter('successful_votes');
const failedVotes = new Counter('failed_votes');
const duplicateVotes = new Counter('duplicate_votes');

const voteSuccessRate = new Rate('vote_success_rate');
const voteDuration = new Trend('vote_duration', true);

// --------------------------------------------------
// k6 options
// --------------------------------------------------

export const options = {
    insecureSkipTLSVerify: true,

    // Authentication is performed in setup().
    // These settings apply to the measured voting phase.
    setupTimeout: '15m',

    batch: AUTH_BATCH_SIZE,
    batchPerHost: AUTH_BATCH_SIZE,

    scenarios: {
        vote_load_test: {
            executor: 'constant-arrival-rate',

            rate: TARGET_RATE,
            timeUnit: '1s',
            duration: TEST_DURATION,

            // 100 requests/sec with a 500ms response time
            // theoretically requires approximately 50 active VUs.
            preAllocatedVUs: 100,
            maxVUs: 300,

            gracefulStop: '30s',
        },
    },

    thresholds: {
        'http_req_failed{endpoint:vote}': [
            'rate<0.01',
        ],

        'http_req_duration{endpoint:vote}': [
            'p(95)<500',
            'p(99)<1000',
        ],

        vote_success_rate: [
            'rate>0.99',
        ],

        vote_duration: [
            'p(95)<500',
            'p(99)<1000',
        ],

        dropped_iterations: [
            'count==0',
        ],

        checks: [
            'rate>0.99',
        ],
    },
};

// --------------------------------------------------
// Helpers
// --------------------------------------------------

function getPhoneNumber(userIndex) {
    return (
        PHONE_PREFIX +
        String(userIndex).padStart(4, '0')
    );
}

function getInstallationId(userIndex) {
    return `k6-device-${userIndex}`;
}

function extractToken(value, depth = 0) {
    if (
        value === null ||
        typeof value !== 'object' ||
        depth > 10
    ) {
        return null;
    }

    const tokenKeys = [
        'accesstoken',
        'access_token',
        'token',
        'jwt',
    ];

    for (const [key, item] of Object.entries(value)) {
        if (
            tokenKeys.includes(key.toLowerCase()) &&
            typeof item === 'string' &&
            item.length > 0
        ) {
            return item;
        }
    }

    for (const item of Object.values(value)) {
        if (item !== null && typeof item === 'object') {
            const token = extractToken(item, depth + 1);

            if (token) {
                return token;
            }
        }
    }

    return null;
}

function getResponseJson(response) {
    try {
        return response.json();
    } catch (_) {
        return null;
    }
}

function getHeaders(endpoint) {
    return {
        headers: {
            'Content-Type': 'application/json',
            Accept: 'application/json',
        },
        tags: {
            endpoint,
        },
        timeout: '30s',
    };
}

// --------------------------------------------------
// Authentication phase
// --------------------------------------------------

export function setup() {
    console.log('========================================');
    console.log('AUTHENTICATION PHASE STARTED');
    console.log(`Total test users: ${USER_COUNT}`);
    console.log(`Authentication batch size: ${AUTH_BATCH_SIZE}`);
    console.log('========================================');

    const tokens = new Array(USER_COUNT);

    for (
        let batchStart = 1;
        batchStart <= USER_COUNT;
        batchStart += AUTH_BATCH_SIZE
    ) {
        const batchEnd = Math.min(
            batchStart + AUTH_BATCH_SIZE - 1,
            USER_COUNT
        );

        const sendRequests = [];

        // Send OTP for this batch.
        for (
            let userIndex = batchStart;
            userIndex <= batchEnd;
            userIndex++
        ) {
            const phoneNumber = getPhoneNumber(userIndex);

            sendRequests.push({
                method: 'POST',
                url: SEND_OTP_URL,
                body: JSON.stringify({
                    phoneNumber,
                }),
                params: getHeaders('send_otp'),
            });
        }

        const sendResponses = http.batch(sendRequests);

        // Validate all OTP requests before verification.
        const verifyRequests = [];

        for (let i = 0; i < sendResponses.length; i++) {
            const response = sendResponses[i];
            const userIndex = batchStart + i;

            if (response.status < 200 || response.status >= 300) {
                throw new Error(
                    `Send OTP failed for user ${userIndex}. ` +
                    `Status=${response.status}, Body=${response.body}`
                );
            }

            const phoneNumber = getPhoneNumber(userIndex);

            verifyRequests.push({
                method: 'POST',
                url: VERIFY_OTP_URL,
                body: JSON.stringify({
                    phoneNumber,
                    otp: TEST_OTP,
                    device: {
                        installationId:
                            getInstallationId(userIndex),
                        platform: 'Android',
                    },
                }),
                params: getHeaders('verify_otp'),
            });
        }

        // Verify OTP for this batch and collect JWTs.
        const verifyResponses = http.batch(verifyRequests);

        for (let i = 0; i < verifyResponses.length; i++) {
            const response = verifyResponses[i];
            const userIndex = batchStart + i;

            if (response.status < 200 || response.status >= 300) {
                throw new Error(
                    `OTP verification failed for user ${userIndex}. ` +
                    `Status=${response.status}, Body=${response.body}`
                );
            }

            const responseJson = getResponseJson(response);
            const token = extractToken(responseJson);

            if (!token) {
                throw new Error(
                    `JWT not found for user ${userIndex}. ` +
                    `Response=${response.body}`
                );
            }

            tokens[userIndex - 1] = {
                userIndex,
                phoneNumber: getPhoneNumber(userIndex),
                token,
            };
        }

        console.log(
            `Authenticated users: ${batchEnd}/${USER_COUNT}`
        );
    }

    if (tokens.some((item) => !item || !item.token)) {
        throw new Error(
            'Authentication incomplete. Not all 1,000 JWTs were collected.'
        );
    }

    console.log('========================================');
    console.log('AUTHENTICATION COMPLETED');
    console.log(`JWTs collected: ${tokens.length}`);
    console.log('Starting measured vote phase...');
    console.log('========================================');

    return {
        tokens,
    };
}

// --------------------------------------------------
// Voting phase: 100 requests/sec for 10 seconds
// --------------------------------------------------

export default function (data) {
    // Global iteration index for this scenario.
    // Each scheduled iteration receives a unique JWT.
    const iterationIndex = exec.scenario.iterationInTest;

    if (
        iterationIndex < 0 ||
        iterationIndex >= data.tokens.length
    ) {
        throw new Error(
            `Invalid iteration index: ${iterationIndex}`
        );
    }

    const user = data.tokens[iterationIndex];

    const payload = JSON.stringify({
        shareCode: SHARE_CODE,
        optionId: OPTION_ID,
        customAnswer: CUSTOM_ANSWER,
        reason: REASON,
    });

    const response = http.post(
        VOTE_URL,
        payload,
        {
            headers: {
                'Content-Type': 'application/json',
                Accept: 'application/json',
                Authorization: `Bearer ${user.token}`,
            },
            tags: {
                endpoint: 'vote',
            },
            timeout: '60s',
        }
    );

    voteDuration.add(response.timings.duration);

    const isSuccess =
        response.status >= 200 &&
        response.status < 300;

    const responseBody = response.body || '';

    const isDuplicate =
        response.status === 409 ||
        /already\s*(voted|submitted)|duplicate/i.test(
            responseBody
        );

    voteSuccessRate.add(isSuccess);

    if (isSuccess) {
        successfulVotes.add(1);
    } else {
        failedVotes.add(1);

        if (isDuplicate) {
            duplicateVotes.add(1);
        }

        console.error(
            `VOTE FAILED | ` +
            `User=${user.userIndex} | ` +
            `Status=${response.status} | ` +
            `Duplicate=${isDuplicate} | ` +
            `Duration=${response.timings.duration.toFixed(2)}ms | ` +
            `Body=${responseBody}`
        );
    }

    check(response, {
        'vote returned 2xx': () => isSuccess,
    });
}

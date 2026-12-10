
import http from 'k6/http';
import { check } from 'k6';

// ============================================
// CONFIGURATION
// ============================================

const BASE_URL = __ENV.BASE_URL || 'https://localhost:7086';

const SEND_OTP_URL = `${BASE_URL}/api/v1/auth/send`;
const VERIFY_OTP_URL = `${BASE_URL}/api/v1/auth/verify`;

const TEST_OTP = __ENV.TEST_OTP || '123456';

const USER_COUNT = 50;

const PHONE_PREFIX = '+919999900';

// ============================================
// TEST CONFIGURATION
// ============================================

export const options = {
    insecureSkipTLSVerify: true,

    scenarios: {
        authentication_flow: {
            executor: 'per-vu-iterations',
            vus: USER_COUNT,
            iterations: 1,
            maxDuration: '2m',
        },
    },

    thresholds: {
        http_req_failed: ['rate<0.01'],
        http_req_duration: ['p(95)<500'],
        checks: ['rate>0.99'],

        'http_req_duration{endpoint:send_otp}': [
            'p(95)<500',
        ],

        'http_req_duration{endpoint:verify_otp}': [
            'p(95)<500',
        ],
    },
};

// ============================================
// AUTHENTICATION WORKFLOW
// ============================================

export default function () {

    // Each VU gets a different phone number.
    const userIndex = __VU;

    const phoneNumber =
        `${PHONE_PREFIX}${String(userIndex).padStart(3, '0')}`;

    const installationId = `k6-device-${userIndex}`;

    // Generate different IP address for each VU
    // Format: 192.168.1.1, 192.168.1.2, ... 192.168.1.255, 192.168.2.1, etc.
    const ipOctet3 = Math.floor((userIndex - 1) / 255) + 1;
    const ipOctet4 = ((userIndex - 1) % 255) + 1;
    const simulatedIp = `192.168.${ipOctet3}.${ipOctet4}`;

    const headers = {
        'Content-Type': 'application/json',
        Accept: 'application/json',
        'X-Forwarded-For': simulatedIp,
    };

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

    const sendSuccess = check(sendResponse, {
        'send OTP: accepted': (r) =>
            r.status === 200 || r.status === 202,
    });

    if (!sendSuccess) {
        console.error(
            `SEND OTP FAILED | User=${userIndex} | ` +
            `Phone=${phoneNumber} | Status=${sendResponse.status} | ` +
            `Body=${sendResponse.body}`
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

    const verifySuccess = check(verifyResponse, {
        'verify OTP: successful': (r) =>
            r.status === 200,
    });

    if (!verifySuccess) {
        console.error(
            `VERIFY OTP FAILED | User=${userIndex} | ` +
            `Phone=${phoneNumber} | Status=${verifyResponse.status} | ` +
            `Body=${verifyResponse.body}`
        );

        return;
    }

    console.log(
        `AUTH SUCCESS | User=${userIndex} | Phone=${phoneNumber}`
    );
}

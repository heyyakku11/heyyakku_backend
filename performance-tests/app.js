// Load test: 50 virtual users calling GET /api/v1/app/version.
// Run: k6 run performance-tests/app.js
// import http from 'k6/http';
// import { check, sleep } from 'k6';

// const BASE_URL ='https://localhost:7086';

// export const options = {
//   insecureSkipTLSVerify: true,

//   scenarios: {
//     app_version_load_test: {
//       executor: 'constant-vus',
//       vus: 200,
//       duration: '2m',
//     },
//   },

//   thresholds: {
//     http_req_failed: ['rate<0.01'],
//     http_req_duration: ['p(50)<200', 'p(95)<500', 'p(99)<1000'],
//     checks: ['rate>0.99'],
//   },
// };

// export default function () {
//   const response = http.get(`${BASE_URL}/api/v1/app/version?platform=android&version=1.0.10`, {
//     headers: {
//       Accept: 'application/json',
//     },
//     timeout: '5s',
//     tags: { name: 'GET /api/v1/app/version' },
//   });

//   check(response, {
//     'status is 200': (r) => r.status === 200,
//     'response body is not empty': (r) => !!r.body && r.body.length > 0,
//     'response is JSON': (r) => !!r.headers['Content-Type']?.includes('application/json'),
//   });

//   // Each user waits 1 s between requests, so 50 users send about 50 requests per second.
//   sleep(1);
// }


//test 2 spike load test

// import http from 'k6/http';
// import { check, sleep } from 'k6';

// const BASE_URL = 'https://localhost:7086';

// export const options = {
//   insecureSkipTLSVerify: true,

//   scenarios: {
//     app_version_spike_test: {
//       executor: 'ramping-vus',

//       startVUs: 10,

//       stages: [
//         // Normal traffic
//         { duration: '30s', target: 10 },

//         // Sudden spike
//         { duration: '5s', target: 100 },

//         // Sustain spike
//         { duration: '30s', target: 100 },

//         // Extreme spike
//         { duration: '5s', target: 200 },

//         // Sustain extreme traffic
//         { duration: '30s', target: 200 },

//         // Drop traffic and observe recovery
//         { duration: '5s', target: 10 },

//         // Recovery period
//         { duration: '30s', target: 10 },

//         // Shutdown
//         { duration: '5s', target: 0 },
//       ],
//     },
//   },

//   thresholds: {
//     http_req_failed: ['rate<0.01'],
//     http_req_duration: [
//       'p(50)<200',
//       'p(95)<500',
//       'p(99)<1000',
//     ],
//     checks: ['rate>0.99'],
//   },
// };

// export default function () {
//   const response = http.get(
//     `${BASE_URL}/api/v1/app/version?platform=android&version=1.0.10`,
//     {
//       headers: {
//         Accept: 'application/json',
//       },
//       timeout: '5s',
//       tags: {
//         name: 'GET /api/v1/app/version',
//       },
//     }
//   );

//   check(response, {
//     'status is 200': (r) => r.status === 200,
//     'response body is not empty': (r) =>
//       !!r.body && r.body.length > 0,
//     'response is JSON': (r) =>
//       !!r.headers['Content-Type']?.includes('application/json'),
//   });

//   sleep(1);
// }


//test3 app hitting 10 requests per second for 2 minutes


import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = 'https://localhost:7086';

export const options = {
  insecureSkipTLSVerify: true,

  scenarios: {
    app_version_db_test: {
      executor: 'constant-arrival-rate',

      rate: 10,
      timeUnit: '1s',
      duration: '2m',

      // Maximum 10 iterations starting per second.
      preAllocatedVUs: 10,
      maxVUs: 50,
    },
  },

  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: [
      'p(50)<200',
      'p(95)<500',
      'p(99)<1000',
    ],
    checks: ['rate>0.99'],
    dropped_iterations: ['count==0'],
  },
};

export default function () {
  const response = http.get(
    `${BASE_URL}/api/v1/app/version?platform=android&version=1.0.10`,
    {
      headers: {
        Accept: 'application/json',
      },
      timeout: '5s',
      tags: {
        name: 'GET /api/v1/app/version',
      },
    }
  );

  check(response, {
    'status is 200': (r) => r.status === 200,
    'response body is not empty': (r) =>
      !!r.body && r.body.length > 0,
    'response is JSON': (r) =>
      !!r.headers['Content-Type']?.includes('application/json'),
  });
}
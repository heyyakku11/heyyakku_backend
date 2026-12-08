
import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = 'https://localhost:7086';

export const options = {
  insecureSkipTLSVerify: true,

  scenarios: {
    plans_load_test: {
      executor: 'constant-arrival-rate',
      rate: 200,
      timeUnit: '1s',
      duration: '5m',
      preAllocatedVUs:100,
      maxVUs: 400,
    },
  },

  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: [
      'p(50)<200',
      'p(95)<500',
      'p(99)<1000',
    ],
    dropped_iterations: ['count==0'],
    checks: ['rate>0.99'],
  },
};

export default function () {
  const response = http.get(
    `${BASE_URL}/api/v1/plans`,
    {
      headers: {
        Accept: 'application/json',
      },
      timeout: '5s',
      tags: {
        name: 'GET /api/v1/plans',
      },
    }
  );

  check(response, {
    'status is 200': (r) => r.status === 200,
    'response body is not empty': (r) =>
      !!r.body && r.body.length > 0,
    'response is JSON': (r) =>
      r.headers['Content-Type']?.includes('application/json'),
  });
}

"""Frozen predictor inference; fitting is deliberately absent."""
import numpy as np
import torch
from torch import nn
HISTORY = 32

HORIZONS = (1, 5)

FEATURES = ['service_mode', 'route_samples', 'route_possible_candidates', 'object_size_x', 'object_size_y', 'object_size_z', 'local_pose_x', 'local_pose_y', 'local_pose_z', 'yaw_deg', 'local_velocity_x', 'local_velocity_z', 'local_predicted_x', 'local_predicted_z', 'block_speed_mps', 'head_speed_mps', 'head_angular_dps', 'nearby_blockers', 'geometry_triangles', 'active_obstacles', 'nearest_obstacle_m', 'ahead_obstacle_m', 'ahead_obstacles', 'current_projection_valid', 'since_grab_s']

CHANNELS = FEATURES + ['past_search_ms', 'past_frame_interval_ms', 'past_available', 'history_observed']

COST = CHANNELS.index('past_search_ms')

AVAILABLE = CHANNELS.index('past_available')

OBSERVED = CHANNELS.index('history_observed')

def tree_features(x):
    parts = [x[:, -1, :len(FEATURES)], x[:, -1, AVAILABLE, None]]
    for lag in (1, 2, 5, 10, 20, 32):
        parts.append(x[:, -lag, [COST, CHANNELS.index('past_frame_interval_ms')]])
    for size in (8, 32):
        parts.extend([x[:, -size:, COST].mean(axis=1)[:, None], x[:, -size:, COST].std(axis=1)[:, None]])
        for name in ('ahead_obstacle_m', 'nearest_obstacle_m', 'block_speed_mps', 'local_velocity_x', 'local_velocity_z'):
            index = CHANNELS.index(name)
            parts.extend([x[:, -size:, index].mean(axis=1)[:, None], (x[:, -1, index] - x[:, -size, index])[:, None]])
    return np.concatenate(parts, axis=1)

class TemporalConv(nn.Module):

    def __init__(self, width):
        super().__init__()
        self.convs = nn.ModuleList()
        inputs = len(CHANNELS)
        for d in (1, 2, 4, 8):
            self.convs.append(nn.Conv1d(inputs, width, 3, dilation=d))
            inputs = width
        self.output = nn.Linear(width, 2)

    def forward(self, x):
        for conv, d in zip(self.convs, (1, 2, 4, 8)):
            x = torch.relu(conv(nn.functional.pad(x, (2 * d, 0))))
        return self.output(x[:, :, -1])

def simple_predictions(x):
    last = x[:, -1, COST].astype(np.float64)
    ema = np.zeros(len(x))
    for i, w in enumerate(x):
        known = (w[:, AVAILABLE] > 0) & (w[:, OBSERVED] > 0)
        v = w[known, COST]
        if not len(v):
            continue
        s = float(v[0])
        for value in v[1:]:
            s = 0.2 * value + 0.8 * s
        ema[i] = s
    out = {'persistence': np.repeat(last[:, None], 2, axis=1), 'ema': np.repeat(ema[:, None], 2, axis=1)}
    p = np.zeros((len(x), 2))
    for i, w in enumerate(x):
        v = w[(w[:, AVAILABLE] > 0) & (w[:, OBSERVED] > 0), COST][-8:]
        if len(v) < 2:
            p[i] = v[-1] if len(v) else 0
            continue
        z = np.arange(len(v))
        slope = np.sum((z - z.mean()) * (v - v.mean())) / np.sum((z - z.mean()) ** 2)
        intercept = v.mean() - slope * z.mean()
        p[i] = [intercept + slope * (len(v) - 1 + h + 1) for h in HORIZONS]
    out['trend'] = np.clip(p, 0, 500)
    return out

def tcn_predict(model, x, norm):
    mean = np.asarray(norm['x_mean'], np.float32)
    scale = np.asarray(norm['x_scale'], np.float32)
    a = ((x - mean) / scale).copy()
    a[:, :, AVAILABLE] = x[:, :, AVAILABLE]
    a[:, :, OBSERVED] = x[:, :, OBSERVED]
    a[x[:, :, OBSERVED] == 0] = 0
    model.eval()
    pred = []
    with torch.no_grad():
        for batch in np.array_split(a, max(1, (len(a) + 511) // 512)):
            pred.append(model(torch.from_numpy(batch.transpose(0, 2, 1).copy())).numpy())
    y = np.concatenate(pred) * np.asarray(norm['y_scale']) + np.asarray(norm['y_mean'])
    return np.clip(y, 0, 500)

"""Task I6 Phase 1: PyTorch LSTM Autoencoder architecture.

Architecture flow (input and output shape: (batch_size, seq_len, num_features)):
    x: (B, T, F)
      -> LSTM Encoder        -> final top-layer hidden state h_T: (B, H)
      -> Latent Bottleneck   -> compressed representation z: (B, L)
      -> RepeatVector(T)     -> repeated latent sequence: (B, T, L)
      -> LSTM Decoder        -> decoded hidden sequence: (B, T, H)
      -> Linear Layer        -> reconstructed sequence x_hat: (B, T, F)
"""
from __future__ import annotations

import torch
import torch.nn as nn


class RepeatVector(nn.Module):
    """Repeats a 2D latent vector (batch_size, latent_dim) across seq_len timesteps."""

    def __init__(self, seq_len: int) -> None:
        super().__init__()
        if seq_len < 1:
            raise ValueError("seq_len must be >= 1")
        self.seq_len = seq_len

    def forward(self, z: torch.Tensor) -> torch.Tensor:
        # z: (B, L) -> (B, T, L)
        return z.unsqueeze(1).expand(-1, self.seq_len, -1).contiguous()

    def extra_repr(self) -> str:
        return f"seq_len={self.seq_len}"


class LSTMAutoencoder(nn.Module):
    """Sequence-to-sequence LSTM Autoencoder for multivariate sensor windows."""

    def __init__(
        self,
        seq_len: int,
        num_features: int,
        hidden_dim: int = 64,
        latent_dim: int = 16,
        num_layers: int = 1,
        dropout: float = 0.0,
    ) -> None:
        super().__init__()
        if seq_len < 2 or num_features < 1:
            raise ValueError("seq_len must be >= 2 and num_features >= 1")
        if hidden_dim < 1 or latent_dim < 1 or num_layers < 1:
            raise ValueError("hidden_dim, latent_dim, and num_layers must be >= 1")

        self.seq_len = seq_len
        self.num_features = num_features
        self.hidden_dim = hidden_dim
        self.latent_dim = latent_dim
        self.num_layers = num_layers
        self.dropout = dropout if num_layers > 1 else 0.0

        self.encoder = nn.LSTM(
            input_size=num_features,
            hidden_size=hidden_dim,
            num_layers=num_layers,
            batch_first=True,
            dropout=self.dropout,
        )
        self.bottleneck = nn.Linear(hidden_dim, latent_dim)
        self.repeat_vector = RepeatVector(seq_len)
        self.decoder = nn.LSTM(
            input_size=latent_dim,
            hidden_size=hidden_dim,
            num_layers=num_layers,
            batch_first=True,
            dropout=self.dropout,
        )
        self.reconstruction = nn.Linear(hidden_dim, num_features)

    def encode(self, x: torch.Tensor) -> torch.Tensor:
        """Encode (B, T, F) -> latent bottleneck z of shape (B, L)."""
        _, (h_n, _) = self.encoder(x)
        return self.bottleneck(h_n[-1])

    def decode(self, z: torch.Tensor) -> torch.Tensor:
        """Decode latent bottleneck z (B, L) -> reconstructed sequence (B, T, F)."""
        repeated = self.repeat_vector(z)
        dec_out, _ = self.decoder(repeated)
        return self.reconstruction(dec_out)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        """Reconstruct input window x of shape (B, T, F) -> x_hat of shape (B, T, F)."""
        if x.ndim != 3 or x.shape[1] != self.seq_len or x.shape[2] != self.num_features:
            raise ValueError(
                f"Expected input shape (B, {self.seq_len}, {self.num_features}), got {tuple(x.shape)}"
            )
        return self.decode(self.encode(x))

    def architecture_config(self) -> dict:
        return {
            "seq_len": self.seq_len,
            "num_features": self.num_features,
            "hidden_dim": self.hidden_dim,
            "latent_dim": self.latent_dim,
            "num_layers": self.num_layers,
            "dropout": self.dropout,
        }

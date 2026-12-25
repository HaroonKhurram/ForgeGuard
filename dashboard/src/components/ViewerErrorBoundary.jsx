import { Component } from 'react';

export default class ViewerErrorBoundary extends Component {
  state = { error: null };

  static getDerivedStateFromError(error) {
    return { error };
  }

  componentDidCatch(error) {
    console.error('3D viewer failed, showing 2D fallback:', error);
  }

  render() {
    return this.state.error ? this.props.fallback : this.props.children;
  }
}

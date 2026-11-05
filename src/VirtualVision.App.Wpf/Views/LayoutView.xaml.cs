using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using VirtualVision.ViewModels;

namespace VirtualVision.Views
{
    /// <summary>
    /// Keeps Viewport.Children in sync with the ViewModel's Objects collection. Classic WPF 3D
    /// (Viewport3D.Children) has no ItemsSource/data-binding support for its child visuals - unlike a
    /// 2D ItemsControl, this has to be done by hand in code-behind, which is why this view isn't pure XAML.
    /// </summary>
    public partial class LayoutView : UserControl
    {
        private readonly Dictionary<LayoutObjectViewModel, ModelVisual3D> _visuals = new Dictionary<LayoutObjectViewModel, ModelVisual3D>();

        public LayoutView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var oldVm = e.OldValue as LayoutViewModel;
            if (oldVm != null)
            {
                ((INotifyCollectionChanged)oldVm.Objects).CollectionChanged -= OnObjectsChanged;
                foreach (var obj in oldVm.Objects)
                {
                    Detach(obj);
                }
            }

            var newVm = e.NewValue as LayoutViewModel;
            if (newVm != null)
            {
                ((INotifyCollectionChanged)newVm.Objects).CollectionChanged += OnObjectsChanged;
                foreach (var obj in newVm.Objects)
                {
                    Attach(obj);
                }
            }
        }

        private void OnObjectsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (LayoutObjectViewModel obj in e.OldItems)
                {
                    Detach(obj);
                }
            }

            if (e.NewItems != null)
            {
                foreach (LayoutObjectViewModel obj in e.NewItems)
                {
                    Attach(obj);
                }
            }
        }

        private void Attach(LayoutObjectViewModel obj)
        {
            var visual = new ModelVisual3D();
            visual.Content = obj.Geometry;
            ApplyTransform(visual, obj);

            obj.PropertyChanged += Obj_PropertyChanged;
            _visuals[obj] = visual;
            Viewport.Children.Add(visual);
        }

        private void Detach(LayoutObjectViewModel obj)
        {
            obj.PropertyChanged -= Obj_PropertyChanged;

            ModelVisual3D visual;
            if (_visuals.TryGetValue(obj, out visual))
            {
                Viewport.Children.Remove(visual);
                _visuals.Remove(obj);
            }
        }

        private void Obj_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            var obj = sender as LayoutObjectViewModel;
            if (obj == null)
            {
                return;
            }

            if (e.PropertyName == "X" || e.PropertyName == "Y" || e.PropertyName == "Z" || e.PropertyName == "RotationY")
            {
                ModelVisual3D visual;
                if (_visuals.TryGetValue(obj, out visual))
                {
                    ApplyTransform(visual, obj);
                }
            }
        }

        private static void ApplyTransform(ModelVisual3D visual, LayoutObjectViewModel obj)
        {
            // Order matters: recenter the raw geometry on its own origin, scale it to the scene's
            // unit convention, rotate about that (now-centered) origin, then place it in world space.
            // This is what makes a millimeter-scale CAD import and a built-in primitive behave the
            // same way under the same X/Y/Z/RotationY properties, regardless of the source file's units.
            var group = new Transform3DGroup();
            group.Children.Add(new TranslateTransform3D(-obj.LocalCenterOffset.X, -obj.LocalCenterOffset.Y, -obj.LocalCenterOffset.Z));
            group.Children.Add(new ScaleTransform3D(obj.Scale, obj.Scale, obj.Scale));
            group.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), obj.RotationY)));
            group.Children.Add(new TranslateTransform3D(obj.X, obj.Y, obj.Z));
            visual.Transform = group;
        }
    }
}

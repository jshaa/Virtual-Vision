using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixToolkit.Wpf;
using Microsoft.Win32;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// The 3D layout scene: a palette of addable built-in object types (camera/robot/conveyor), a
    /// "load CAD file" action for real meshes, and a selected-object property editor (position/rotation).
    /// Purely a visual reference scene - not wired to the TCP equipment tabs, which model the actual
    /// communication endpoints.
    /// </summary>
    public sealed class LayoutViewModel : ObservableObject, ITabViewModel
    {
        private readonly Dictionary<LayoutObjectType, int> _counters;
        private LayoutObjectViewModel _selectedObject;

        public string Header
        {
            get { return "3D 레이아웃"; }
        }

        public ObservableCollection<LayoutObjectViewModel> Objects { get; private set; }

        public LayoutObjectViewModel SelectedObject
        {
            get { return _selectedObject; }
            set
            {
                if (SetProperty(ref _selectedObject, value))
                {
                    DeleteSelectedCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public IRelayCommand AddCameraCommand { get; private set; }
        public IRelayCommand AddRobotCommand { get; private set; }
        public IRelayCommand AddConveyorCommand { get; private set; }
        public IRelayCommand LoadCadModelCommand { get; private set; }
        public IRelayCommand DeleteSelectedCommand { get; private set; }
        public IRelayCommand ClearAllCommand { get; private set; }

        public LayoutViewModel()
        {
            Objects = new ObservableCollection<LayoutObjectViewModel>();
            _counters = new Dictionary<LayoutObjectType, int>();

            AddCameraCommand = new RelayCommand(delegate { AddPrimitive(LayoutObjectType.Camera, "카메라"); });
            AddRobotCommand = new RelayCommand(delegate { AddPrimitive(LayoutObjectType.Robot, "로봇"); });
            AddConveyorCommand = new RelayCommand(delegate { AddPrimitive(LayoutObjectType.Conveyor, "컨베이어"); });
            LoadCadModelCommand = new RelayCommand(LoadCadModel);
            DeleteSelectedCommand = new RelayCommand(DeleteSelected, CanDeleteSelected);
            ClearAllCommand = new RelayCommand(delegate
            {
                Objects.Clear();
                _counters.Clear();
                SelectedObject = null;
            });
        }

        private void AddPrimitive(LayoutObjectType type, string displayName)
        {
            int count;
            _counters.TryGetValue(type, out count);
            count++;
            _counters[type] = count;

            var obj = LayoutObjectViewModel.CreatePrimitive(type, string.Format("{0} {1}", displayName, count));
            PlaceAndSelect(obj);
        }

        private void LoadCadModel()
        {
            var dialog = new OpenFileDialog();
            dialog.Filter = "3D 모델 파일 (*.obj;*.stl;*.3ds;*.lwo;*.off;*.ply)|*.obj;*.stl;*.3ds;*.lwo;*.off;*.ply|모든 파일 (*.*)|*.*";
            dialog.Title = "CAD/3D 모델 파일 불러오기";

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if (extension == ".step" || extension == ".stp" || extension == ".iges" || extension == ".igs" || extension == ".sldprt" || extension == ".sldasm")
            {
                MessageBox.Show(
                    "STEP/IGES/SLDPRT 같은 CAD 커널 포맷은 삼각형 메시가 아니라서 직접 불러올 수 없습니다.\n\n" +
                    "CAD 프로그램(예: FreeCAD - 무료)에서 '내보내기(Export)'로 .stl 또는 .obj 파일로 변환한 후 다시 불러와주세요.",
                    "지원하지 않는 파일 형식",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                var importer = new ModelImporter();
                var model = importer.Load(dialog.FileName);
                var label = Path.GetFileNameWithoutExtension(dialog.FileName);
                var obj = LayoutObjectViewModel.CreateFromModel(label, model, dialog.FileName);
                PlaceAndSelect(obj);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format("모델 파일을 불러오지 못했습니다.\n\n{0}", ex.Message),
                    "불러오기 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void PlaceAndSelect(LayoutObjectViewModel obj)
        {
            var offset = (Objects.Count % 5) * 1.4 - 1.4;
            obj.X = offset;
            obj.Z = offset;
            Objects.Add(obj);
            SelectedObject = obj;
        }

        private bool CanDeleteSelected()
        {
            return SelectedObject != null;
        }

        private void DeleteSelected()
        {
            if (SelectedObject == null)
            {
                return;
            }

            Objects.Remove(SelectedObject);
            SelectedObject = null;
        }
    }
}
